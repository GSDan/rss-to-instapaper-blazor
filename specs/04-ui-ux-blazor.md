# 04 - UI & UX Specification (Blazor WASM)

## 0. Component Library

The client uses **MudBlazor** for all UI: `MudLayout`/`MudAppBar`/`MudDrawer` for the shell, `MudCard`, `MudButton`/`MudIconButton`, `MudTextField`/`MudSelect`/`MudNumericField` bound to the existing `EditContext` (validation and server errors still flow through `ValidationMessageStore`), `MudDialog` for the add/edit/delete dialogs, `MudTable`, `MudChip` for status badges and `ISnackbar` for toasts. Bootstrap is not used. Fonts are system fonts (no CDN), and icons are MudBlazor's inline SVG Material icons. Light/dark follows the system preference.

## 1. Route & Navigation Map

| Route | Authorization | Purpose / Description |
|---|---|---|
| `/setup` | Anonymous (Unprovisioned only) | First-run setup wizard: Seeds admin user and (optionally) global Instapaper OAuth Client ID/Secret and Public Base URL. |
| `/login` | Anonymous | Cookie authentication form. |
| `/register` | Anonymous | Invite token acceptance and user account registration. Opened via `/register#token=inv_…` (token in the fragment). |
| `/` | Authorize | High-level feed dashboard showing cards with health status, statistics, and sync schedules. |
| `/settings` | Authorize | Personal settings: Instapaper connection (OAuth connect or pasted token), password change. |
| `/admin` | Authorize (Admin only) | Invite generation, user list, and global application configuration (Instapaper Client ID/Secret, Public Base URL). |
| `/feeds/{id}` | Authorize | Feed drill-down: Per-article status table, error messages, and manual sync action. |

---

## 2. Component Design & Interactivity

### First-Run Setup Wizard (`/setup`)
- Implementation: `Pages/Setup.razor` (layout `CenteredLayout`, no navigation chrome; shared with `/login`), `Provisioning/SetupModel.cs` (form model and rules), `Provisioning/ProvisioningState.cs` (cached status).
- Redirects automatically to `/` if instance is already provisioned (`GET /api/bootstrap/status`).
- Form inputs:
  - Admin Username (`autocomplete="username"`)
  - Admin Password + confirmation (masked, `autocomplete="new-password"`), with a hint describing the password policy. Identity's defaults apply: at least 6 characters, upper- and lower-case letters, a digit and a symbol.
  - *Optional section "Instapaper OAuth app"*: off by default, behind a switch. When off, it shows a note that users can still paste an access token and that OAuth can be configured later in `/admin`. When on:
    - Instapaper Client ID
    - Instapaper Client Secret (masked; sent verbatim)
    - Public Base URL (pre-filled from the browser's current origin), with the resulting redirect URI (`{origin}/api/instapaper/callback`) shown live while typing, for registration in the Instapaper developer dashboard.
  - The OAuth fields, including the pre-filled URL, are only sent when the section is switched on.
- Validation:
  - Client-side rules give instant feedback and are reported together in one pass: required credentials, matching confirmation, client ID/secret pairing, and the URL must be a bare `http(s)` origin.
  - The server remains authoritative. Its `ValidationProblemDetails` errors are mapped onto the matching inputs, and errors for unknown fields are shown as a general alert.
- Outcomes:
  - `200`: the server has signed the admin in and issued a new anti-forgery token. Redirect to the dashboard.
  - `403` (someone else finished setup): show "already set up" with a link into the app.
  - Anti-forgery `400`: fetch a fresh token and ask the user to resubmit.
  - Network failure: show a general error.

### App-wide Client Behaviour
- `ApiAuthenticationStateProvider` (src/Client/Auth) is backed by `GET /api/auth/me`:
  - The auth cookie is HttpOnly, so the client asks the server who is signed in.
  - A `401` or `428` from `/me`, or a network failure, means anonymous.
  - The result is cached until `Refresh()`, which runs after login and setup, or until an API call reports `401`.
  - `CurrentUser` exposes the full `MeResponse`, e.g. for the Instapaper banner.
- Pages are deny-by-default: `Pages/_Imports.razor` applies `[Authorize]`, and only `/setup`, `/login`, `/register` and the not-found page opt out with `[AllowAnonymous]`.
- `AuthorizeRouteView` handles access:
  - Anonymous users are sent to `/login?returnUrl=<current page>`.
  - Signed-in users without permission (e.g. non-admins on `/admin`) see a "Not allowed" message.
- `ProvisioningGuard` (wrapping the `Router` in `App.razor`) redirects every route to `/setup` while unprovisioned:
  - It renders nothing until the status is known, so other pages never flash up or call APIs that would answer `428`.
  - It re-checks on each navigation while unprovisioned; once provisioned, the status is cached.
  - If the status call fails, it shows a "Can't reach the server" panel with a Retry button.
- `AntiforgeryHandler` (`DelegatingHandler`, src/Client/Http) handles the anti-forgery token:
  - It copies the `XSRF-TOKEN` cookie into the `X-XSRF-TOKEN` header on `POST`/`PUT`/`PATCH`/`DELETE`, and only for requests to the app's own origin. The token is never sent elsewhere.
  - It reads the cookie fresh for every request (via the `wwwroot/js/cookies.js` module) because the server rotates the token on sign-in and sign-out. Tokens are never cached in .NET memory or stored in `localStorage`.
  - If no token exists yet, it first calls `GET /api/bootstrap/status` to obtain one.
  - A `400` with problem `type` `urn:rss-to-instapaper:antiforgery` is surfaced as an error and not retried automatically.
- On `401`, the client redirects to `/login`:
  - `SessionExpiryHandler` (after `AntiforgeryHandler` in the HttpClient pipeline) turns a `401` from any API call into "session ended", via the `AuthSession` signal.
  - The auth state flips to anonymous and the route view redirects to `/login?returnUrl=…`.
  - `401`s from `/api/auth/login` (wrong credentials) and `/api/auth/me` (not signed in) are excluded.
- The signed-in username and a **Sign out** button are shown in the top bar. Sign out:
  - calls `POST /api/auth/logout`, then
  - does a **full page reload** to `/login`, which discards everything the previous session left in client memory.
- If the user has no Instapaper credentials or pushes are blocked, a persistent banner on every page links to `/settings`.

### Login (`/login`)
- `Pages/Login.razor`, `CenteredLayout`.
- Fields: Username (`autocomplete="username"`) and Password (`autocomplete="current-password"`), both required.
- `returnUrl` query parameter:
  - It is honoured only if it is an app-local path (`ReturnUrl.Sanitize`), which prevents open redirects.
  - Absolute URLs, `//host`, `/\host`, control characters and `/login` itself all fall back to `/`.
- Already signed in on arrival: go straight to `returnUrl`.
- Outcomes:
  - `200`: await `Auth.Refresh()` so the target page sees the new state, then navigate to `returnUrl`.
  - `401`: show one generic "invalid username or password" message.
  - `429`: show "too many attempts".
  - Anti-forgery `400`: fetch a fresh token and ask the user to resubmit.
  - In every failure case the password field is cleared.

### Main Feed Dashboard (`/`)
- Shows user's active feeds with masked URLs for privacy.
- Status Badges:
  - `Healthy` (Green)
  - `Warning` (Amber - indicating articles undergoing retry backoff)
  - `Error` (Red - consecutive poll failures or invalid credentials)
- Quick Stats: Total items synced, last poll time, next scheduled poll.
- Last and next poll are shown as informal relative times (`Feeds/RelativeTime.cs`: "2 hours ago", "in a few seconds"), with the exact local time as a tooltip. A feed that is scheduled shows "in a few seconds" and one being read shows "syncing now". The text re-renders every 30 seconds.
- The feed site's favicon, if it has one, is shown to the left of the title (`Feeds/FeedFavicon.razor`, via `GET /api/feeds/{id}/favicon`). Nothing is shown when there is none.
- Direct link to drill-down view (`/feeds/{id}`).
- Manual sync button (`Feeds/SyncButton.razor`) at the top right of each card, using inlined Material Symbols icons in light blue: `sync` when idle (enabled), `hourglass_check` when a sync is scheduled (disabled), a spinning `progress_activity` while syncing (disabled). While any feed is not idle, the dashboard re-reads `GET /api/feeds` every 3 seconds so the buttons follow along.

### Toasts
- `Feeds/ToastService` (scoped) and `Feeds/ToastHost` (in `MainLayout`, bottom right) show a green confirmation for 4 seconds, dismissible. Because the host is in the layout, a toast raised just before navigating survives it.
- Messages: "Feed added!" (add modal), "Changes saved" (edit modal), "Feed deleted" (after delete, on the dashboard).

### Add Feed Modal with Live Backfill Preview
- The modal opens with only the Feed URL field. The rest of the form (title, backfill, poll interval, content mode) appears once the feed has been checked:
  - The check runs on blur, on Enter, or from the **Check feed** button (`POST /api/feeds/inspect`). Enter never adds a feed until the form is open.
  - Success opens the form and pre-fills the title from the feed when it is blank.
  - A feed the user already has (`400` on `feedUrl`) shows its error under the URL field and the form stays closed. So does an unreadable feed (`422`) or an unreachable server.
  - If the check itself fails with another server error, the form opens with an empty title ("You can still add it").
  - `POST /api/feeds` repeats the duplicate check, so adding can't create a duplicate either.
- Adding reads the feed before the request returns (the button shows "Adding…" meanwhile), so the new card appears with its article counts and `/feeds/{id}` already lists the articles. The card shows the "sync scheduled" state until the next tick sends them to Instapaper.
- Interactive backfill configuration:
  - Number input: `[ 5 ]`
  - Unit dropdown: `[ Days | Weeks | Months ]`
  - Reactive label: `Import last [ 5 ] [ Months ▾ ] (22 items found)`
- Content Mode Options:
  - Option 1: Send URL only (Instapaper scrapes webpage).
  - Option 2: Push article content directly from feed.
- Content Warning Banner:
  - Appears dynamically if feed items lack `<content:encoded>` or full HTML tags.
  - Checkbox: "Fall back to URL scrape if full content is missing" (default: checked).

### Feed Article Drill-Down (`/feeds/{id}`)
- Displays table of articles discovered for the feed:
  - Date published
  - Article title & link
  - Delivery mode (`Direct Content` vs `URL Scrape`)
  - Status badge (`Pushed`, `Pending`, `Retrying (x/3)`, `Failed`)
  - Error tooltip for failed/retrying articles
  - "Manual Sync" button for on-demand push of a specific item.
- Every article row that is not already `Pushed` (so `Pending`, `Failed` and skipped ones) has a light-blue `sync` icon button on the right ("Sync this article now"). It calls `POST /api/feeds/{id}/articles/{articleId}/sync`:
  - While the request runs the icon becomes a spinning `progress_activity` and the button is disabled.
  - `Pushed`: the toast "Article sent to Instapaper".
  - `Pending` (transient failure): an inline notice that Instapaper couldn't take the article now and it will be retried automatically. `Failed`: an inline notice with Instapaper's error.
  - `409` (not connected, or pushes blocked): an inline notice with the server's message.
  - Afterwards the feed header and the article list are reloaded.
- The header has the same manual sync button as the dashboard cards (`Feeds/SyncButton.razor`). While the feed is not idle the page re-reads it every 3 seconds, and when the sync finishes it reloads the article table too.
- Status filter (All / Pending / Pushed / Failed / Skipped) and pagination.
- `Retrying (x/3)` is shown for `Pending` articles with `RetryCount > 0`, along with the next retry time.
- Edit is an icon button (Material Symbols `edit`) in the header (`Feeds/EditFeedModal.razor`, `PUT /api/feeds/{id}`). The modal changes title, poll interval and content mode (plus the URL-fallback checkbox when pushing content). Changing the content mode shows "This will only apply to articles synced from now on." Server errors map onto the fields.
- Delete: see below.
- Delete is a red icon button (Material Symbols `delete_forever`) in the header. It asks "Delete this feed? Any synced articles will remain in your Instapaper account." and, once confirmed, calls `DELETE /api/feeds/{id}` and returns to the dashboard.

### Personal Settings (`/settings`)
- **Instapaper connection card**:
  - *Connected*: shows the Instapaper username (or "Connected with access token"), connected date, and a **Disconnect** button.
  - *Blocked*: red alert with the reason (e.g. "HTTP 401: token revoked") and guidance: reconnect for `401`/`403`, **Resume** button for `402` (quota) once resolved.
  - *Not connected*:
    - **Connect Instapaper** button (full-page navigation to `/api/instapaper/connect`), shown only when `instapaperOAuthAvailable` is true. Note shown: "Only works for accounts allowed by this Instapaper app (Owner Only apps: the app owner only)."
    - **Paste an access token** field (masked) with a short how-to (Instapaper developer dashboard → Applications → Generate access token).
  - Handles `?instapaper=connected` / `?instapaper=error&reason=…` query parameters with a success/error toast.
- **Change password** form (current, new, confirm) via `PUT /api/user/password`:
  - Server errors are shown on their fields (`ServerValidation`); a wrong current password appears on the "Current password" input.
  - On success, a confirmation is shown and the form is cleared, so no passwords are kept in memory.
  - A note explains that other signed-in devices are signed out within a few minutes.

### Register (`/register`)
- `Pages/Register.razor`, `CenteredLayout`, `[AllowAnonymous]`.
- Reads the invite token from the URL fragment (`InviteLinks.TryReadToken`). Without one, it shows "invite link incomplete" instead of the form.
- Fields: Username, Password and confirmation, plus the password-policy hint.
- Outcomes:
  - `201`: await `Auth.Refresh()`, then go to the dashboard, signed in as the new user.
  - `400`: field errors are shown on their inputs. The `inviteToken` error has no input, so it appears as an alert.
  - `429` and anti-forgery failures are handled as on the login page.

### Admin (`/admin`)
- `Pages/Admin.razor`, `[Authorize(Roles = "Admin")]`. Its nav link is only rendered for admins, and non-admins who open the URL see "Not allowed". Access is enforced by the API either way.
- **Invites:**
  - An expiry input (1–30 days, default 7) and a generate button.
  - The full invite URL is displayed **once**, built from `PublicBaseUrl` when configured (what invitees can reach), otherwise from the current origin.
  - A copy button uses the Clipboard API (`wwwroot/js/clipboard.js`). Over plain HTTP, where that API is unavailable, the button says to copy manually from the read-only field.
- **Users:** a table of username, role, created date, Instapaper connected (yes/no) and feed count. No feed details are shown.
- **Instapaper OAuth app:**
  - Client ID.
  - Client Secret: write-only. A placeholder shows "Configured – leave blank to keep", and the input is cleared after saving.
  - Public Base URL, with a live preview of the redirect URI to register with Instapaper.
  - Clearing the Client ID turns OAuth off.
  - Server errors are mapped onto the fields.
