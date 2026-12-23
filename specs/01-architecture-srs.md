# 01 - System Requirements & Architectural Specification (SRS / SAD)

## 1. Architectural Overview & Hosting Constraints
The application is structured as a single-container, self-hosted appliance implementing the **Backend-for-Frontend (BFF)** pattern. An ASP.NET Core host serves a Blazor WebAssembly (WASM) Single Page Application, exposes authenticated Minimal APIs, executes asynchronous background feed orchestration, and manages local persistence. Its server and client internals are packaged as reusable libraries (`Server.Core` and `Client.Core`) with thin host entry points; see `07-extensibility.md` for composition hooks, feed limits, outbound network policies, and UI extension slots.

```
+-----------------------------------------------------------------------------------+
| Host Container (Docker: mcr.microsoft.com/dotnet/aspnet:11.0)                     |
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
- **Container Base Image:** `mcr.microsoft.com/dotnet/aspnet:11.0` (Alpine or Chiseled Ubuntu).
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
- **Cookie Flags:** `HttpOnly = true`, `Secure = SameAsRequest` (allows local LAN HTTP or reverse-proxy HTTPS via `X-Forwarded-Proto`), `SameSite = SameSiteMode.Lax`. The cookie is persistent with a 14-day sliding expiry.
- **Session Revocation:** the cookie is re-validated against the user's security stamp every 5 minutes. A password change, a deleted user or a forced sign-out therefore ends other sessions within that window. `GET /api/auth/me` signs out a cookie whose user no longer exists.
- **Forwarded Headers:**
  - `UseForwardedHeaders` runs first in the pipeline and honours `X-Forwarded-Proto` and `X-Forwarded-For`. It only trusts the nearest hop (`ForwardLimit = 1`), and only when that hop is loopback or in `ReverseProxy:TrustedNetworks`.
  - That setting defaults to the private ranges `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16` and `fc00::/7`, so a proxy on a Docker bridge network or the LAN works with no configuration.
  - Setting the list replaces the defaults. Narrow it when untrusted clients can reach port 8080 directly: they could otherwise spoof their IP for rate limiting.
- **Authorization is deny-by-default:**
  - A fallback policy requires an authenticated user on every endpoint without explicit metadata.
  - Public endpoints opt out with `.AllowAnonymous()`: the static assets, the SPA fallback, `/healthz`, `/api/bootstrap/*`, `/api/auth/login` and the `/api/*` 404 catch-all.
  - The Blazor client mirrors this with `@attribute [Authorize]` in `Pages/_Imports.razor`, which is UX only.
- **Anti-Forgery:** see *Anti-Forgery (CSRF) Protection* below.
- **Roles:** `ApplicationUser.Role` is emitted as a `ClaimTypes.Role` claim at sign-in and enforced with `.RequireAuthorization(AuthorizationPolicies.Admin)` (role `Admin`).

### Credential Protection
- **Account lockout:** 5 consecutive failed passwords lock the account for 15 minutes, and a locked account fails even with the correct password. A successful sign-in resets the count.
- **Per-IP rate limiting:** credential endpoints (`POST /api/auth/login`, `POST /api/bootstrap`, `POST /api/auth/register-with-token` and `PUT /api/user/password`) allow 10 attempts per client IP per minute. This is configurable under `Security:AuthRateLimit` (`PermitLimit`, `Window`). Excess requests get `429` with `Retry-After`. Lockout stops guessing against one account; the rate limit stops one client spraying passwords across many accounts.
- **No account enumeration:**
  - Unknown username, wrong password and locked account all return the same `401` body.
  - For unknown usernames the server still runs a PBKDF2 verification against a dummy hash, so response timing matches a real check.

### Response Headers
Every response carries:
- `X-Content-Type-Options: nosniff`
- `X-Frame-Options: DENY` and `Content-Security-Policy: frame-ancestors 'none'` (against clickjacking)
- `Referrer-Policy: same-origin`
- `Cross-Origin-Opener-Policy: same-origin`
- a restrictive `Permissions-Policy`

A full script/style CSP is out of scope for now. Blazor WebAssembly needs `'wasm-unsafe-eval'` and a hash for its inline import map, which should be added as a separately tested change. HSTS is left to the TLS-terminating proxy, because the app itself may legitimately be served over plain HTTP on the LAN.

### Anti-Forgery (CSRF) Protection
The browser attaches the auth cookie automatically, so every state-changing request must also prove it came from the app's own script. `SameSite=Lax` on the auth cookie is defence in depth only, and is not relied on. Homelab deployments commonly host other apps on sibling subdomains (`*.example.com`), which count as *same-site* and would bypass it.

**Token pair (ASP.NET Core `IAntiforgery`, double-submit):**

| Cookie | Contents | Flags |
|---|---|---|
| `.RssToInstapaper.Antiforgery` | Cookie token | `HttpOnly`, `SameSite=Strict`, `Secure=SameAsRequest`, `Path=/` |
| `XSRF-TOKEN` | Request token (script-readable so the client can echo it) | `SameSite=Strict`, `Secure` when HTTPS, `Path=/`, **not** `HttpOnly` |

- The request token is cryptographically bound to the cookie token **and** to the authenticated user's id, and both are protected by the Data Protection key ring (`/app/data/keys`). A token stolen from another session, or issued to a different user, does not validate.
- `__Host-` cookie prefixes are not used because they force `Secure`, and plain-HTTP LAN access is a supported deployment.

**Issuance & rotation:**
- Every safe-method request (`GET`, `HEAD`, `OPTIONS`, `TRACE`) under `/api/*` refreshes the `XSRF-TOKEN` cookie for the current user. Non-API paths (SPA shell, static assets, `/healthz`) do not issue tokens.
- Any endpoint that changes the authenticated principal (`POST /api/bootstrap`, `POST /api/auth/login`, `POST /api/auth/logout`, `POST /api/auth/register-with-token` when it signs in) **must** issue a token for the new principal in the same response. Set `HttpContext.User` to the new principal first, then call `IAntiforgery.IssueRequestToken`. Otherwise the client's next mutation fails.

**Validation:**
- Every `POST`, `PUT`, `PATCH` and `DELETE` under `/api/*` requires the `X-XSRF-TOKEN` header. This includes anonymous endpoints (`/api/bootstrap`, `/api/auth/login`, `/api/auth/register-with-token`), which defends against login CSRF and instance hijacking during first run. There are no per-endpoint exemptions.
- Enforced by `ApiAntiforgeryMiddleware`. The built-in `UseAntiforgery()` only validates form-bound endpoints, and this API is JSON-only.
- Pipeline order: forwarded headers → security headers → provisioning gate (`428`) → authentication → authorization (`401`/`403`) → rate limiting (`429`) → anti-forgery (`400`) → endpoint (validation `400`, business logic). An expired session therefore surfaces as `401`, not as a token failure.
- Failure: `400` `application/problem+json` with `type: "urn:rss-to-instapaper:antiforgery"`. The request has no side effects, and a warning is logged without the token value.

**Supporting rules:**
- Request bodies are JSON only. Minimal-API JSON endpoints only match `application/json` requests, so a form-encoded or `text/plain` body (the only kinds an HTML form or "simple" cross-site request can send) never reaches a handler. It falls through to the `/api/{**path}` catch-all and gets `404`. This is a second barrier independent of the token.
- `GET` endpoints never change state. The only exceptions are the OAuth navigations `GET /api/instapaper/connect` and `/callback` (top-level browser redirects that cannot carry a header), which are protected by the user-bound OAuth `state` instead (§5.1).
- No CORS policy is configured, so cross-origin script cannot read responses or the `XSRF-TOKEN` cookie.
- The cookie `Secure` flags depend on `Request.IsHttps`. Behind a TLS-terminating proxy this requires the forwarded-headers configuration above.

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
- Uses internal `PeriodicTimer` (evaluating every 60 seconds) to query SQLite for active (non-deleted, non-paused) feeds where `NextPollUtc <= DateTime.UtcNow`.
- Feeds are dispatched across a bounded worker channel (`Channel<Guid>`) using `Parallel.ForEachAsync` (default concurrency: 4 workers). Each worker resolves its own scoped `AppDbContext`.
- On the same tick, articles belonging to active (non-paused) feeds with `Status == Pending` and `NextRetryUtc <= DateTime.UtcNow` are pushed, independently of their feed's poll schedule.
- After each poll, `NextPollUtc = now + effectiveInterval`, where `effectiveInterval` clamps `PollIntervalMinutes` to the user's current `IFeedLimitsService` bounds (`07-extensibility.md` §3). Poll failures increment `ConsecutiveFailureCount`; a successful poll resets it.

A newly added feed (`POST /api/feeds`) gets one immediate poll inside the request, so its articles are visible straight away. If that poll succeeds the feed is made due again, so the next tick pushes the pending articles to Instapaper and then schedules the following poll. The repeat read is harmless because items already stored are ignored. If the poll fails, the feed waits a full interval as for any failed poll.

### Per-Poll Article Processing
1. Fetch and parse the feed (RSS 2.0 and Atom).
2. For each item compute `ArticleDeduplicationHash = SHA256(FeedId + (item guid ?? link ?? title + published))`. Items already stored are ignored.
3. New items: on the feed's first poll, items older than the backfill cutoff are stored as `SkippedBacklog`; everything else is stored as `Pending` with `Title`, `Authors`, `ImageUrl`, `Categories`, `Summary` and `ContentHtml` captured so retries never need to re-fetch the feed. The feed's own image URL (if any) is also refreshed on `FeedSubscription.ImageUrl`.
4. Pending articles are pushed sequentially per user (with a configurable small delay between pushes, default 1s) to avoid triggering rate limits.

### Instapaper API v2 Ingestion Specifications
- **Endpoint:** `POST https://www.instapaper.com/api/2/bookmarks` (base URL configurable).
- **Authentication:** `Authorization: Bearer <access_token>` using the feed owner's decrypted access token.
- **Body:** `Content-Type: application/json`.
- **Payload Mapping:**
  - `url`: Article link from RSS `<link>` / Atom `<link rel="alternate">`.
  - `title`: Article title (always sent; omitting it makes Instapaper look it up synchronously).
  - `author`: Comma-separated article authors from the feed (RSS `<author>` / `<dc:creator>` or Atom `<author>`, with RFC 2822 `email (Name)` / `Name <email>` values normalized to the display name and deduplicated) with the feed title in parentheses, e.g. `Patrick Klepek, Rob Zacny (Remap Radio articles feed)`. When the article has no author information, the feed title alone without parentheses.
  - `image`: HTTP(S) image URL resolved in order: (1) an explicit article image/thumbnail tag (`<media:thumbnail>`, `<media:content>` with image medium/type, `<itunes:image>`, `<image>`, or an image `<enclosure>` / `<link rel="enclosure">`); (2) the `src` of the first `<img>` in the article content (falling back to HTML in the summary); (3) the feed's image tag (RSS `<channel><image><url>`, Atom `<logo>`/`<icon>`, or `<itunes:image>`); (4) the feed site's verified favicon URL (resolved from the feed's origin/parent domains only, never leaking private feed paths or query strings). Omitted when none is available.
  - `tags`: All categories listed on the feed item (RSS `<category>` or Atom `<category label/term>`, trimmed and deduplicated), serialized as an array of tag objects `[{"name": "Recipes"}]`. Omitted when the item has no categories.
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
- `PUT /api/user/credentials` first verifies the token with `GET {BaseUrl}/api/2/me` (`Authorization: Bearer <token>`, `200` = valid, `401`/`403` = rejected, see https://www.instapaper.com/developers/v2/reference/account). Only a valid token is encrypted and stored, together with the account's `id` and `username` from the response. A rejected token is refused (`400`) and, when Instapaper can't be reached to check it, nothing is saved (`502`).
- Only the HTTP status is used, never the error `message`. The `premium` flag is not stored.

### 5.3 Disconnect
`DELETE /api/user/credentials` removes the stored token and Instapaper identity fields. Pending articles remain `Pending` until a new connection is made.
