# 01 - System Requirements & Architectural Specification (SRS / SAD)

## 1. Architectural Overview & Hosting Constraints
The application is structured as a single-container, self-hosted appliance implementing the **Backend-for-Frontend (BFF)** pattern. An ASP.NET Core host serves a Blazor WebAssembly (WASM) Single Page Application, exposes authenticated Minimal APIs, executes asynchronous background feed orchestration, and manages local persistence.

```
+-----------------------------------------------------------------------------------+
| Host Container (Docker: mcr.microsoft.com/dotnet/aspnet:10.0)                     |
|                                                                                   |
|  +---------------------------+       +-----------------------------------------+  |
|  | Blazor WebAssembly (WASM) | <---> | ASP.NET Core Host                       |  |
|  | SPA Frontend              |       | - BFF Anti-Forgery / SameSite Cookies   |  |
|  +---------------------------+       | - Minimal APIs                          |  |
|                                      | - Feed Ingestion (BackgroundService)    |  |
|                                      | - Instapaper API v2 Client              |  |
|                                      +-----------------------------------------+  |
|                                                           |                       |
|                                           +---------------+---------------+       |
|                                           |                               |       |
|                                           v                               v       |
|                            +----------------------------+   +-------------------+ |
|                            | EF Core SQLite Provider    |   | Data Protection   | |
|                            | (/app/data/app.db)         |   | (/app/data/keys)  | |
|                            +----------------------------+   +-------------------+ |
+-------------------------------------------|-------------------------------|-------+
                                            v                               v
                         Mounted Host Volume (/var/lib/docker/volumes/... -> /app/data)
```

### Container & Filesystem Topography
- **Container Base Image:** `mcr.microsoft.com/dotnet/aspnet:10.0` (Alpine or Chiseled Ubuntu).
- **Mounted Volume Directory:** Single volume mount target at `/app/data`.
  - `/app/data/app.db`: SQLite database file (`PRAGMA journal_mode=WAL;`).
  - `/app/data/keys`: Ephemeral key repository used by `Microsoft.AspNetCore.DataProtection` to ensure encryption keys survive container destruction, recreation, and updates.
- **Network Boundary:** Ingress via reverse proxy (Caddy, Traefik, Nginx) over internal Docker bridge networks; listens internally on port `8080` (HTTP).

---

## 2. Authentication, Authorization & Security Architecture

### First-Run State Detection & Bootstrapping
1. A middleware evaluates `SystemStateService.IsProvisionedAsync()`, backed by `AppSettings.IsProvisioned` and cached in memory once `true`.
2. While `IsProvisioned == false`, the system is in an unprovisioned state:
   - All API routes return `428 Precondition Required` except `/api/bootstrap/*` and `/healthz`.
   - Blazor WASM calls `GET /api/bootstrap/status` on load and routes any navigation to `/setup` (Interactive First-Run Wizard).
3. The wizard accepts:
   - Admin **Username** and **Password** (required; hashed with ASP.NET Core Identity's default PBKDF2 hasher).
   - Global Instapaper OAuth 2.0 **Client ID** and **Client Secret** (optional; can be set later in `/admin`. Without them, users can only connect by pasting an access token, see §4).
   - **Public Base URL** (optional; required for the OAuth connect flow, see §4).
4. Upon successful submission, the system writes global settings, seeds the primary admin account, signs the admin in, and sets `IsProvisioned = true` in a single transaction. Subsequent calls to `POST /api/bootstrap` return `403 Forbidden`.

### Session Management & Anti-Forgery
- **BFF Cookie Flow:** Authentication utilizes ASP.NET Core Identity cookie authentication (`Identity.Application`).
- **Cookie Flags:** `HttpOnly = true`, `Secure = SameAsRequest` (allows local LAN HTTP or reverse-proxy HTTPS via `X-Forwarded-Proto`), `SameSite = SameSiteMode.Lax`.
- **Forwarded Headers:** `UseForwardedHeaders` honours `X-Forwarded-Proto` / `X-Forwarded-For` from the reverse proxy.
- **Anti-Forgery:** State-changing endpoints (`POST`, `PUT`, `DELETE`) require a valid request token via `X-XSRF-TOKEN` header validated by ASP.NET Core AntiForgery middleware. The server issues the request token in a JavaScript-readable `XSRF-TOKEN` cookie; the WASM client echoes it in the header.
- **Roles:** `ApplicationUser.Role` is emitted as a `ClaimTypes.Role` claim at sign-in and enforced with `RequireAuthorization(p => p.RequireRole("Admin"))`.

### Token Encryption at Rest
- User-specific Instapaper OAuth 2.0 access tokens and the global Client Secret are stored in the database as encrypted strings.
- Encryption is implemented via `IDataProtector` from `Microsoft.AspNetCore.DataProtection`:
  ```csharp
  services.AddDataProtection()
      .PersistKeysToFileSystem(new DirectoryInfo(@"/app/data/keys"))
      .SetApplicationName("RssToInstapaperApp");
  ```
- Domain service `ITokenEncryptionService` encapsulates `Protect()` and `Unprotect()` operations before persisting or fetching tokens.

---

## 3. Background Ingestion & Scheduling Engine

### Concurrency & Engine Lifecycle
- Ingestion is implemented via a native `BackgroundService` (`FeedPollingBackgroundService`).
- Uses internal `PeriodicTimer` (evaluating every 60 seconds) to query SQLite for active feeds where `NextPollUtc <= DateTime.UtcNow`.
- Feeds are dispatched across a bounded worker channel (`Channel<Guid>`) using `Parallel.ForEachAsync` (default concurrency: 4 workers). Each worker resolves its own scoped `AppDbContext`.
- On the same tick, articles with `Status == Pending` and `NextRetryUtc <= DateTime.UtcNow` are pushed, independently of their feed's poll schedule.
- After each poll, `NextPollUtc = now + PollIntervalMinutes`. Poll failures increment `ConsecutiveFailureCount`; a successful poll resets it.

### Per-Poll Article Processing
1. Fetch and parse the feed (RSS 2.0 and Atom).
2. For each item compute `ArticleDeduplicationHash = SHA256(FeedId + (item guid ?? link ?? title + published))`. Items already stored are ignored.
3. New items: on the feed's first poll, items older than the backfill cutoff are stored as `SkippedBacklog`; everything else is stored as `Pending` with `Title`, `Summary` and `ContentHtml` captured so retries never need to re-fetch the feed.
4. Pending articles are pushed sequentially per user (with a configurable small delay between pushes, default 1s) to avoid triggering rate limits.

### Instapaper API v2 Ingestion Specifications
- **Endpoint:** `POST https://www.instapaper.com/api/2/bookmarks` (base URL configurable).
- **Authentication:** `Authorization: Bearer <access_token>` using the feed owner's decrypted access token.
- **Body:** `Content-Type: application/json`.
- **Payload Mapping:**
  - `url`: Article link from RSS `<link>` / Atom `<link rel="alternate">`.
  - `title`: Article title (always sent; omitting it makes Instapaper look it up synchronously).
  - `description`: Plain-text RSS `<description>` / Atom `<summary>`, when present (HTML stripped, truncated to 500 chars).
  - `content`: Article HTML, only when `DeliveryType == DirectContent`.
  - `private_source`: Feed title, only when the item has **no link** and content is available (sent with `content`, `url` omitted).
  - `canonicalize` is not sent (defaults to `true`, which resolves redirects).
- **Response:** On success the returned bookmark `id` is stored as `FeedArticle.InstapaperBookmarkId`. Saving a URL that already exists updates the existing bookmark instead of duplicating it, so retries are safe.

---

## 4. Instapaper Error Handling & Retry Policy

Errors return `{"error": {"code": <status>, "message": "…"}}`. Handling branches on HTTP status only; `message` is stored in `LastErrorMessage` / shown to the user but never parsed.

| Status | Category | Action |
|---|---|---|
| `429`, `5xx`, timeout, network failure | `Transient` | Schedule a retry (below). On `429`, also stop pushing for that user for the rest of the current tick, honouring `Retry-After` if present. |
| `400` | `ArticleRejected` | Article goes straight to `Failed`. **Exception:** if the push was URL-only and the article has `ContentHtml`, retry once immediately with `content` attached (`DeliveryType = DirectContent`). |
| `401`, `402`, `403` | `AccountBlocked` | Pause all pushes for that user: set `ApplicationUser.InstapaperBlockedReason`/`InstapaperBlockedUtc`. Articles stay `Pending` and their retry count is not consumed. The user's feeds show `Error`. Pushes resume when the user reconnects / saves a new token, or clicks "Resume" in `/settings`. |
| `404`, other | `ArticleRejected` | Treated as `400` (logged as a configuration error). |

The client throws `InstapaperApiException(StatusCode, Category, Message)`; the worker branches on `Category`. No in-request HTTP retries (no Polly retry): all retries go through the persisted schedule so attempt counts stay accurate across restarts.

### Retry Schedule
- Initial push + up to **3 retries**. After failure *n* (n = 1..3), `RetryCount = n` and `NextRetryUtc = now + delay(n)` where delay(1) = 15m, delay(2) = 60m, delay(3) = 240m, each with ±10% random jitter.
- A transient failure when `RetryCount == 3` (4th attempt) transitions the article to `Failed`, sets `NextRetryUtc = null` and records the error.
- Manual sync (`POST /api/feeds/{feedId}/articles/{articleId}/sync`) pushes immediately regardless of status or schedule; on success the article becomes `Pushed`, on failure the normal rules above apply.

### Feed Health Derivation
- `Error`: `ConsecutiveFailureCount >= 3` (poll failures), or the owner's Instapaper access is blocked / not connected.
- `Warning`: otherwise, if any article is `Failed` or is `Pending` with `RetryCount > 0`.
- `Healthy`: otherwise.

---

## 5. Instapaper Account Connection

Instapaper API v2 uses OAuth 2.0 bearer tokens that **do not expire** (valid until revoked by the user, or the Instapaper app is suspended). Two connection methods are supported:

### 5.1 OAuth 2.0 Authorization Code Flow ("Connect Instapaper")
Available when `AppSettings.InstapaperClientId`, the Client Secret and `PublicBaseUrl` are configured.
1. The user clicks **Connect Instapaper** in `/settings`; the browser navigates to `GET /api/instapaper/connect`.
2. The server generates a random `state`, stores it in a short-lived, HttpOnly, data-protected cookie bound to the current user id, and redirects to `https://www.instapaper.com/oauth2/authorize?client_id=…&redirect_uri=…&response_type=code&state=…`.
3. `redirect_uri` is always `{PublicBaseUrl}/api/instapaper/callback`, built from configuration, never from the request `Host` header.
4. Instapaper redirects to `GET /api/instapaper/callback?code=…&state=…` (or `?error=access_denied…`). The server validates `state` against the cookie and the signed-in user, then `POST`s to `https://www.instapaper.com/oauth2/token` (`application/x-www-form-urlencoded`: `client_id`, `client_secret`, `redirect_uri`, `code`).
5. On success, the `access_token` is encrypted and stored with `user.id` / `user.username`, any blocked state is cleared, and the browser is redirected to `/settings?instapaper=connected`. On failure (`invalid_grant`, `invalid_client`, `unauthorized_client`, `access_denied`, state mismatch) it redirects to `/settings?instapaper=error&reason=<code>`.

**Constraint:** While the Instapaper application is in *Owner Only* mode, only the developer's own Instapaper account can authorize (local/IP callback URLs allowed). For invited users to connect via OAuth, the app must be *Approved*, which requires an `https://` callback on a public, fully qualified domain. Homelab deployments without this use 5.2.

### 5.2 Pasted Access Token
- The user generates an access token in the Instapaper developer dashboard (Applications → app → *Generate access token*) and pastes it into `/settings`.
- The server encrypts and stores it via `PUT /api/user/credentials`. No validation call is made at save time; the first push reveals an invalid token (`401` → blocked state).

### 5.3 Disconnect
`DELETE /api/user/credentials` removes the stored token and Instapaper identity fields. Pending articles remain `Pending` until a new connection is made.
