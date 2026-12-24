# 03 - API & Service Contracts Specification

All endpoints are hosted by the ASP.NET Core backend. Authentication is enforced via session cookie unless marked `[Anonymous]`.

General conventions:
- JSON uses camelCase; enums are serialized as strings. Request bodies must be `application/json`. Endpoints don't match other content types, so such requests get `404` from the API catch-all.
- Validation failures return `400` with an RFC 7807 `ValidationProblemDetails` body.
- While unprovisioned, every `/api/*` route except `/api/bootstrap/*` returns `428`. The SPA shell, static assets and `/healthz` are unaffected.
- Feed/article routes for a feed the caller does not own return `404`.
- **Anti-forgery** (full design in `01-architecture-srs.md` §2):
  - Every `POST`/`PUT`/`PATCH`/`DELETE` under `/api/*` must send the `XSRF-TOKEN` cookie value in an `X-XSRF-TOKEN` header. This applies to `[Anonymous]` routes too.
  - Any `GET /api/*` response refreshes the `XSRF-TOKEN` cookie for the current user. Endpoints that sign a user in or out return a fresh token in the same response.
  - A missing, stale or invalid token returns `400` `application/problem+json` with `"type": "urn:rss-to-instapaper:antiforgery"`, which is distinct from validation failures. The shared constants are in `RssToInstapaper.Shared.Contracts.AntiforgeryContract`.
- **Authorization is deny-by-default:** routes not marked `[Anonymous]` require a signed-in user, and `[Admin]` routes use the `AuthorizationPolicies.Admin` policy. Unauthenticated calls get `401` and non-admins get `403`, never a redirect.
- **Rate-limited routes** (`[RateLimited]`) allow 10 requests per client IP per minute by default and answer `429` with `Retry-After` beyond that.
- Status precedence when several apply: `428` (unprovisioned) → `401`/`403` (auth) → `429` (rate limit) → `400` anti-forgery → `400` body binding and validation → endpoint result.

## 1. System & Authentication Endpoints

### `GET /healthz` [Anonymous]
Liveness check (database reachable). Response: `200 OK` with `Healthy`.

### `GET /api/bootstrap/status` [Anonymous]
```json
// Response: 200 OK
{ "isProvisioned": false }
```

### `POST /api/bootstrap` [Anonymous] [RateLimited]
Provisions the initial instance. Active only when `AppSettings.IsProvisioned == false`. Instapaper and public URL fields are optional.
```json
// Request
{
  "adminUsername": "admin",
  "adminPassword": "SuperSecretPassword123!",
  "instapaperClientId": "client_xyz",        // optional
  "instapaperClientSecret": "secret_abc",    // optional (required if clientId is set)
  "publicBaseUrl": "https://rss.example.com" // optional
}
// Response: 200 OK (admin signed in, Set-Cookie incl. a new XSRF-TOKEN for the admin) | 400 Bad Request | 403 Forbidden (if already provisioned)
```

### `POST /api/auth/login` [Anonymous] [RateLimited]
Signs in with a persistent cookie (14-day sliding expiry). The username is trimmed; the password is used verbatim. When `Security:Auth:AllowEmailLogin` is `true`, `username` accepts an email address or username (`07-extensibility.md` §2.3).
```json
// Request
{
  "username": "dan",
  "password": "UserPassword123!"
}
// Response: 200 OK, empty body (Set-Cookie, incl. a new XSRF-TOKEN for the user)
//         | 400 Bad Request (username/password missing; ValidationProblemDetails)
//         | 401 Unauthorized (wrong password, unknown user or locked account; identical problem body for all three)
//         | 429 Too Many Requests
```

### `POST /api/auth/logout` [Authorize]
Clears authentication cookie and issues a new anonymous `XSRF-TOKEN`. Response: `200 OK`.

### `GET /api/auth/me` [Authorize]
Returns `401` (and clears the cookie) if the signed-in user no longer exists.
```json
// Response: 200 OK
{
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "username": "dan",
  "displayName": null,                        // optional; from IUserDisplayNameProvider (07-extensibility.md §2.3)
  "role": "Admin",
  "hasInstapaperCredentials": true,
  "instapaperUsername": "reader@example.com", // null when not connected
  "instapaperConnectedUtc": "2026-11-11T12:00:00Z", // null when not connected
  "instapaperBlockedReason": null,            // e.g. "HTTP 401: Invalid token"
  "instapaperOAuthAvailable": true,           // Client ID/Secret + PublicBaseUrl configured
  "feedLimits": {                             // from IFeedLimitsService (07-extensibility.md §3)
    "maxActiveFeeds": null,                   // null = unlimited
    "minPollIntervalMinutes": 15,
    "maxPollIntervalMinutes": 1440,
    "allowManualSync": true,
    "manualSyncCooldownSeconds": null
  }
}
```

---

## 2. User & Invite Administration Endpoints
Implementation: `src/Server/Users/` (`InviteEndpoints`, `UserEndpoints`, `AdminEndpoints`). `[Admin]` = `.RequireAuthorization(AuthorizationPolicies.Admin)`.

### `POST /api/invites` [Admin]
Creates a single-use invite for a regular (`User` role) account. Invites never grant admin.
- The token is `inv_` followed by base64url-encoded 256 random bits from a CSPRNG.
- Only its SHA-256 (hex) is stored. The plain token appears only in this response.
- `inviteUrl` carries the token in the URL **fragment**, which browsers never send to the server, so it can't end up in request logs or proxy logs. The client turns it into an absolute link, preferring `publicBaseUrl` over its own origin.
```json
// Request
{
  "expiresInDays": 7   // 1..30
}
// Response: 201 Created
{
  "inviteToken": "inv_Raj7x9P8cLucUlfKTzx5RA3XHciY1HtG7ryT95PrvAg",
  "inviteUrl": "/register#token=inv_Raj7x9P8cLucUlfKTzx5RA3XHciY1HtG7ryT95PrvAg",
  "expiresUtc": "2026-11-18T16:00:00Z"
}
// | 400 Bad Request (expiresInDays out of range)
```

### `POST /api/auth/register-with-token` [Anonymous] [RateLimited]
Consumes the invite (single use) and signs the new user in, issuing a fresh `XSRF-TOKEN` for them.
- All field errors are returned together. The keys are:
  - `inviteToken`: unknown, expired or already used (one generic message for all three)
  - `username`: required or taken; usernames are case-insensitive
  - `password`: required, or fails the Identity password policy
- The invite is consumed in the same transaction that creates the user, by a conditional update (`ConsumedUtc IS NULL AND ExpiresUtc > now`). Two concurrent redemptions can't both succeed, and a failed registration leaves the invite usable.
```json
// Request
{
  "inviteToken": "inv_Raj7x9P8cLucUlfKTzx5RA3XHciY1HtG7ryT95PrvAg",
  "username": "newuser",
  "password": "Password987!"
}
// Response: 201 Created (Set-Cookie, Location: /api/auth/me) | 400 Bad Request | 429 Too Many Requests
```

### `PUT /api/user/password` [Authorize] [RateLimited]
Rate limited because it verifies a password.
- On success the security stamp rotates, which ends the user's **other** sessions at their next validation (≤ 5 minutes). The current session's cookie is re-issued so it stays signed in.
- Error keys:
  - `currentPassword`: required or incorrect
  - `newPassword`: required, or fails the password policy
```json
// Request
{ "currentPassword": "old", "newPassword": "new" }
// Response: 200 OK | 400 Bad Request | 429 Too Many Requests
```

### `GET /api/admin/users` [Admin]
Never includes feed URLs or titles (tenancy isolation): feeds are only counted. Ordered by creation date.
```json
// Response: 200 OK
[
  {
    "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "username": "dan",
    "role": "Admin",
    "createdUtc": "2026-11-11T12:00:00Z",
    "hasInstapaperCredentials": true,
    "feedCount": 4
  }
]
```

### `GET /api/admin/settings` [Admin]
```json
// Response: 200 OK (secret is never returned)
{
  "instapaperClientId": "client_xyz",
  "hasInstapaperClientSecret": true,
  "publicBaseUrl": "https://rss.example.com",
  "oauthRedirectUri": "https://rss.example.com/api/instapaper/callback" // null without publicBaseUrl
}
```

### `PUT /api/admin/settings` [Admin]
Field rules:
- `instapaperClientId`: blank **disables OAuth** and clears the stored secret.
- `instapaperClientSecret`: null or blank keeps the stored secret. A new value is encrypted before storage.
- An ID requires a secret: either one already stored or one in the request. A secret without an ID is rejected.
- `publicBaseUrl`: blank clears it. Otherwise it is normalised and validated like bootstrap (bare http(s) origin; `RssToInstapaper.Shared.Contracts.PublicBaseUrl`).
- Nothing is changed when validation fails.
```json
// Request
{
  "instapaperClientId": "client_xyz",
  "instapaperClientSecret": "new_secret",
  "publicBaseUrl": "https://rss.example.com"
}
// Response: 200 OK with the updated settings (same shape as GET) | 400 Bad Request
```

---

## 3. Instapaper Connection Endpoints

See `01-architecture-srs.md` §5 for the full flow.

### `GET /api/instapaper/connect` [Authorize]
Browser navigation (not XHR). Sets the data-protected `state` cookie (`.RssToInstapaper.OAuthState`: HttpOnly, `SameSite=Lax`, path `/api/instapaper`, 10 minutes, bound to the user id) and responds `302` to `https://www.instapaper.com/oauth2/authorize`. Returns `302 /settings?instapaper=error&reason=not_configured` if OAuth is not configured. The Instapaper origin is configurable via `Instapaper:BaseUrl`.

### `GET /api/instapaper/callback` [Authorize]
Query: `code`, `state` (or `error`, `error_description`, `state`). Validates state, exchanges the code server-side, stores the encrypted token. Responds `302` to `/settings?instapaper=connected` or `/settings?instapaper=error&reason=<code>`.
- The state is single use: the cookie is removed whatever the outcome. A missing, expired, forged or other-user's state gives `state_mismatch` and no exchange is attempted.
- `reason` is always one of a fixed set, never provider text: `not_configured`, `state_mismatch`, `access_denied`, `invalid_grant`, `invalid_client`, `unauthorized_client`, `exchange_failed` (anything else, including network failure), `server_error` (the stored client secret can't be decrypted).

### `PUT /api/user/credentials` [Authorize] [RateLimited]
Verifies a pasted access token with Instapaper, then stores it (encrypted) and clears any blocked state. Rate limited because each call makes Instapaper check an arbitrary token.
- The token is trimmed. It must be non-empty, contain no whitespace and be at most 2048 characters; the error key is `accessToken`. These checks run first, so a malformed token never reaches Instapaper.
- Verification calls `GET https://www.instapaper.com/api/2/me` with `Authorization: Bearer <token>` (`01-architecture-srs.md` §5.2). Only the HTTP status decides the outcome:
  - `200`: valid. The returned `id` and `username` are stored as `InstapaperUserId` / `InstapaperUsername`.
  - `401`, `403`: rejected. `400` on key `accessToken`; nothing is changed, so an existing connection is kept.
  - Anything else (`402`, `429`, `5xx`, timeout, network): the token can't be judged. `502` problem details; nothing is saved and the user can retry.
- The token is never returned by any endpoint.
```json
// Request
{
  "accessToken": "aabbccdd11223344"
}
// Response: 200 OK | 400 Bad Request (empty, contains whitespace, too long, or rejected by Instapaper)
//         | 429 Too Many Requests | 502 Bad Gateway (Instapaper could not verify it)
```

### `DELETE /api/user/credentials` [Authorize]
Removes the stored token and Instapaper identity. Response: `204 No Content`.

### `POST /api/user/credentials/resume` [Authorize]
Clears `InstapaperBlockedReason` so pushes resume (e.g. after a `402` quota reset). Response: `200 OK`.

---

## 4. Feed Management Endpoints

### `POST /api/feeds/inspect` [Authorize]
Inspects an RSS URL in real time prior to creation.
```json
// Request
{
  "feedUrl": "https://private-feed.example.com/rss?token=abc",
  "backfillValue": 3,
  "backfillUnit": "Months" // "Days", "Weeks", "Months"
}

// Response: 200 OK
{
  "title": "Private Security Research Feed",
  "totalItemsInFeed": 45,
  "itemsMatchingBackfill": 18,
  "hasFullContentBodies": false,
  "itemsMissingContentCount": 18,
  "warning": "This feed does not provide full HTML content in <content:encoded> nodes. Articles will be ingested as summaries unless URL fallback is enabled."
}
// 400 Bad Request (ValidationProblemDetails) for an invalid URL or backfill, or if the caller already has this feed (key `feedUrl`); nothing is fetched
// 409 Conflict (ProblemDetails, type: "urn:rss-to-instapaper:feed-limit") if the caller is already at MaxActiveFeeds; nothing is fetched
// 422 Unprocessable Entity if the URL can't be fetched or parsed: { "error": "…" }
```
Duplicates are detected on the normalised URL (scheme and host case, default port and fragment are ignored; path and query, which may hold a private token, are compared exactly). Only the caller's own, non-deleted feeds count. Another user's feed with the same URL, or a feed the caller deleted, is not a duplicate.

### `POST /api/feeds` [Authorize]
Adds the feed and reads it straight away, before responding, so its articles can be listed at once (`GET /api/feeds/{id}/articles`). Items inside the backfill window are stored `Pending` and older ones `SkippedBacklog`, exactly as in a scheduled poll. Nothing is sent to Instapaper during the request.
- **Read worked:** the feed is then due, so the response has `syncState: "Scheduled"` and the next worker tick pushes the pending articles.
- **Read failed:** the feed is still created (`201`). The error is recorded in `lastErrorMessage`, `consecutiveFailureCount` counts it, and the feed waits a full poll interval (`syncState: "Idle"`).
- Re-adding a deleted feed (below) is read the same way, so articles published since it was deleted appear immediately.
```json
// Request
{
  "feedUrl": "https://private-feed.example.com/rss?token=abc",
  "title": "Private Security Research Feed",
  "pollIntervalMinutes": 120,
  "preferFeedContent": true,
  "fallbackToUrlIfContentMissing": true,
  "backfillValue": 3,
  "backfillUnit": "Months"
}
// Response: 201 Created (Location: /api/feeds/{id}, body: FeedSummaryDto as in GET /api/feeds)
//         | 400 Bad Request (validation, pollIntervalMinutes outside user's allowed range, or a duplicate of one of the caller's feeds on key `feedUrl`; same rule as inspect)
//         | 409 Conflict (ProblemDetails, type: "urn:rss-to-instapaper:feed-limit") if the caller is already at MaxActiveFeeds (checked for both new feeds and soft-delete revivals)
```

### `GET /api/feeds` [Authorize]
Returns only the caller's feeds.
```json
// Response: 200 OK
[
  {
    "id": "7cb77c08-e818-40ff-9076-78c6670868f7",
    "title": "Private Security Research Feed",
    "feedUrl": "https://private-feed.example.com/rss?token=abc",
    "imageUrl": "https://private-feed.example.com/logo.png",
    "pollIntervalMinutes": 120,
    "preferFeedContent": true,
    "fallbackToUrlIfContentMissing": true,
    "healthStatus": "Warning",
    "lastErrorMessage": "Article push failed (HTTP 429). Retrying in 15 minutes.",
    "lastPolledUtc": "2026-11-11T15:30:00Z",
    "nextPollUtc": "2026-11-11T17:30:00Z",
    "totalArticlesTracked": 18,
    "pushedArticlesCount": 17,
    "failedArticlesCount": 1,
    "isPaused": false,
    "syncState": "Idle"
  }
]
```

### `GET /api/feeds/{id}` [Authorize]
Response: `200 OK` with a single `FeedSummaryDto` (same shape as a `GET /api/feeds` element) | `404`.

### `GET /api/feeds/{id}/favicon` [Authorize]
The favicon of the site that hosts the feed. Response: `200 OK` with the image (`private, max-age=86400`) | `404` (not the caller's feed, or the site has no usable icon).
- The server looks it up, so the browser never contacts the feed's host. Only the feed URL's origin is used: `/favicon.ico` first, then the `<link rel="icon">` on the home page. If the feed's host has no icon, each parent domain is tried in turn (`feeds.blog.example.com` → `blog.example.com` → `example.com`), same scheme, stopping at the registrable domain. A short rule recognises `co.uk`-style suffixes. IP addresses, single-label hosts and non-default ports have no parents. The feed's path and query (which often hold a private token) are never requested or exposed.
- The type is decided from the image bytes (PNG, ICO, GIF, JPEG, WebP, at most 128 KB). SVG and anything else is refused, since SVG could run script if opened directly. Results are cached per origin: 24 hours when found, 1 hour when not.

### `POST /api/feeds/{id}/sync` [Authorize]
Schedules a manual sync: the feed becomes due, so the worker polls it at its next tick (within a minute). Does nothing while the feed is already syncing or already due.
- Returns `409 Conflict` (`{ "error": "…" }`) if the feed is paused.
- Enforces the caller's `IFeedLimitsService` manual-sync policy (`07-extensibility.md` §3.3): returns `403 Forbidden` (`type: "urn:rss-to-instapaper:manual-sync-disabled"`) when manual sync is disabled, or `429 Too Many Requests` (`type: "urn:rss-to-instapaper:manual-sync-cooldown"`, with `Retry-After`) when `lastPolledUtc` is within `ManualSyncCooldown`.
- Response: `202 Accepted` with the `FeedSummaryDto` | `403` | `404` | `409` | `429`.

### `POST /api/feeds/{id}/pause` [Authorize]
Pauses scheduled polling and background article pushes for the feed (`IsPaused = true`). Idempotent. Paused feeds remain visible and editable, and do not count toward `MaxActiveFeeds`. Response: `200 OK` (`FeedSummaryDto`) | `404`.

### `POST /api/feeds/{id}/resume` [Authorize]
Resumes a paused feed (`IsPaused = false`). Idempotent when already active. When paused and `MaxActiveFeeds` is set, atomically checks that the caller is below `MaxActiveFeeds`; otherwise returns `409 Conflict` (`ProblemDetails`, `type: "urn:rss-to-instapaper:feed-limit"`). Response: `200 OK` (`FeedSummaryDto`) | `404` | `409`.

`FeedSummaryDto.syncState` (string): `Idle`, `Scheduled` (due at the next tick, whether from a manual sync or a new feed) or `Syncing` (tracked in memory by `FeedSyncTracker`). A feed stays `Syncing` for the whole tick (poll, article pushes and health refresh), so clients see the new timestamps, counts and health together once it returns to `Idle`.


### `PUT /api/feeds/{id}` [Authorize]
Feed URL and backfill are immutable after creation. Changing `preferFeedContent` or `fallbackToUrlIfContentMissing` only affects articles ingested afterwards. `pollIntervalMinutes` must fall within the caller's `IFeedLimitsService` range (`MinPollIntervalMinutes..MaxPollIntervalMinutes`).
```json
// Request
{
  "title": "Renamed Feed",
  "pollIntervalMinutes": 60,
  "preferFeedContent": false,
  "fallbackToUrlIfContentMissing": true
}
// Response: 200 OK (FeedSummaryDto) | 400 | 404
```

### `DELETE /api/feeds/{id}` [Authorize]
Soft-deletes the feed: `DeletedUtc` is set, so it is no longer polled, listed or readable (`404`). Its tracked articles are kept, and bookmarks already in Instapaper are untouched. Response: `204 No Content` | `404`.

`POST /api/feeds` with the URL of a feed the caller deleted revives that record instead of creating one (same `id`, `201 Created`): title, interval and content options come from the request, `isPaused` is cleared (`false`), health and errors are reset, it is read immediately and then becomes due for a sync, and its article history is kept so nothing is pushed twice. The original backfill cutoff is kept. Reviving counts toward `MaxActiveFeeds`.

### `GET /api/feeds/{id}/articles` [Authorize]
```json
// Query: ?page=1&pageSize=20&statusFilter=Failed   (pageSize max 100; statusFilter optional)
// Response: 200 OK
{
  "items": [
    {
      "id": "9bb67f81-9b16-419b-a0da-b7b51b7524bb",
      "title": "Zero-Day Vulnerability Report",
      "authors": "Patrick Klepek, Rob Zacny",
      "imageUrl": "https://private-feed.example.com/images/zero-day.jpg",
      "categories": ["Feature", "Subscriber Only"],
      "articleUrl": "https://private-feed.example.com/posts/zero-day",
      "publishedUtc": "2026-11-10T08:00:00Z",
      "status": "Failed",
      "deliveryType": "UrlScrapeFallback",
      "retryCount": 3,
      "nextRetryUtc": null,
      "lastErrorMessage": "Instapaper API Rate limit exceeded (HTTP 429)"
    }
  ],
  "totalCount": 1,
  "page": 1,
  "pageSize": 20
}
```

### `POST /api/feeds/{feedId}/articles/{articleId}/sync` [Authorize]
Pushes one article to Instapaper immediately, without waiting for the feed's next tick. It works for an article in any status (`SkippedBacklog`, `Pending`, `Failed` or `Pushed`) and ignores its retry schedule. Always `200 OK` when the push was attempted; the body reports the outcome.
- A `Failed` or `SkippedBacklog` article starts over with a fresh retry budget (`RetryCount` 0), so a transient failure leaves it `Pending` with retry 1 scheduled. A `Pending` article keeps its retry count, so the normal rules apply (a transient failure on the 4th attempt makes it `Failed`).
- The error policy in `01-architecture-srs.md` §4 applies as for scheduled pushes. A `401`/`402`/`403` from Instapaper leaves the article `Pending` and pauses the user's pushes, and the response still reports `Pending`.
- The feed's health is refreshed afterwards, so a rejected article turns the feed to `Warning` straight away.
- `404` for an unknown article or one in another user's feed, with nothing changed and Instapaper not contacted.
```json
// Response: 200 OK
{
  "status": "Pushed",                      // or "Pending" (transient failure, retry scheduled) / "Failed"
  "syncedAtUtc": "2026-11-11T16:15:00Z",   // null unless Pushed
  "lastErrorMessage": null
}
// 404 Not Found (not the caller's article)
// 409 Conflict if the user has no Instapaper credentials, pushes are blocked, or the stored token can't be decrypted
//   (in which case the user is blocked): { "error": "…" }. Instapaper is not contacted.
```
