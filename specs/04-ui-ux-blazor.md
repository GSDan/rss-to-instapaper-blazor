# 04 - UI & UX Specification (Blazor WASM)

## 0. Component Library

The client uses **MudBlazor** for all UI: `MudLayout`/`MudAppBar`/`MudDrawer` for the shell, `MudCard`, `MudButton`/`MudIconButton`, `MudTextField`/`MudSelect`/`MudNumericField` bound to the existing `EditContext` (validation and server errors still flow through `ValidationMessageStore`), `MudDialog` for the add/edit/delete dialogs, `MudTable`, `MudChip` for status badges and `ISnackbar` for toasts. Bootstrap is not used. Fonts are system fonts (no CDN), and icons are MudBlazor's inline SVG Material icons. Light/dark follows the system preference. All views must be responsive across smartphone and desktop displays and fully usable via touch without a mouse or physical keyboard (see §3).

## 1. Route & Navigation Map

| Route | Authorization | Purpose / Description |
|---|---|---|
| `/setup` | Anonymous (Unprovisioned only) | First-run setup wizard: Seeds admin user and (optionally) global Instapaper OAuth Client ID/Secret and Public Base URL. |
| `/login` | Anonymous | Cookie authentication form. |
| `/register` | Anonymous | Invite token acceptance and user account registration. Opened via `/register#token=inv_…` (token in the fragment). |
| `/` | Authorize | High-level feed dashboard showing cards with health status, statistics, and sync schedules. |
| `/settings` | Authorize | Personal settings: Instapaper connection (OAuth connect or pasted token), password change, and link to About. |
| `/about` | Anonymous | Project overview, version, copyright, GitHub source repository link, and GNU AGPL-3.0-or-later license summary. |
| `/admin` | Authorize (Admin only) | Invite generation, user list, and global application configuration (Instapaper Client ID/Secret, Public Base URL). |
| `/feeds/{id}` | Authorize | Feed drill-down: Single-column per-article card list, error messages, and manual sync action. |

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
- Pages are deny-by-default: `Pages/_Imports.razor` applies `[Authorize]`, and only `/setup`, `/login`, `/register`, `/about` and the not-found page opt out with `[AllowAnonymous]`.
- `AuthorizeRouteView` handles access:
  - Anonymous users are sent to `/login?returnUrl=<current page>` (except on `/` when a host supplies `IClientUiExtensions.AnonymousHomeOverride`, which renders that component instead of redirecting; `07-extensibility.md` §5.2).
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
- The signed-in name (`Auth.CurrentUser?.DisplayName` when provided, falling back to the Identity username; `07-extensibility.md` §2.3) and a **Sign out** button are shown in the top bar on `sm+` viewports; on narrow (`xs`) smartphone viewports the signed-in name is moved out of the top bar (into the navigation drawer) so the menu toggle, app title and **Sign out** button remain uncluttered on a single row. Sign out:
  - calls `POST /api/auth/logout`, then
  - does a **full page reload** to `/login`, which discards everything the previous session left in client memory.
- The navigation drawer uses `DrawerVariant.Responsive` (docked on desktop, collapsible temporary overlay on mobile/tablet that starts closed and closes after navigation).
- **Plain-HTTP LAN boot compatibility:** `wwwroot/js/crypto-shim.js` (loaded before `blazor.webassembly.js` in `wwwroot/index.html`) defines a minimal `crypto.subtle` (`SHA-256` `digest` only) fallback when `globalThis.crypto.subtle` is absent on non-HTTPS, non-`localhost` origins, satisfying `.NET 11`'s `dotnet.js` startup check while remaining a no-op on HTTPS and `localhost`.
- If the user has no Instapaper credentials or pushes are blocked, a persistent banner on every page links to `/settings`. When a host supplies `IClientUiExtensions.MainBannerExtra` (`07-extensibility.md` §5.2), it renders directly adjacent to this banner inside `<AuthorizeView>`.

### Login (`/login`)
- `Pages/Login.razor`, `CenteredLayout`.
- Fields: Username (`autocomplete="username"`) and Password (`autocomplete="current-password"`), both required. When `IClientUiExtensions.UseEmailLogin` is `true` (`07-extensibility.md` §5.2), the identifier field switches to `"Email"` (`InputType.Email`, `InputMode.email`, `autocomplete="email"`) with email-specific validation/error text on `/login`, `/setup`, and `/register`, keeping JSON property names unchanged.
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
- Shows user's feeds (both active and paused) with masked URLs for privacy.
- Status Badges:
  - `Healthy` (Green)
  - `Warning` (Amber - indicating articles undergoing retry backoff)
  - `Error` (Red - consecutive poll failures or invalid credentials)
  - `Paused` (Neutral/outlined chip shown when `isPaused == true`; next poll displays "paused" and the manual sync button is disabled)
- Active-feed limit indicator: when `Me.FeedLimits.MaxActiveFeeds` is non-null, displays the active count (e.g., `3 / 5 active feeds`) in the dashboard header alongside any host-provided `DashboardLimitNotice` slot (`07-extensibility.md` §5.2), and disables the **Add feed** button while at capacity. When `MaxActiveFeeds` is null (default), no limit counter is shown.
- Quick Stats: Total items synced, last poll time, next scheduled poll.
- Last and next poll are shown as informal relative times (`Feeds/RelativeTime.cs`: "2 hours ago", "in a few seconds"), with the exact local time as a tooltip on pointer devices; essential status information never relies on hover. A feed that is scheduled shows "in a few seconds" and one being read shows "syncing now". A shared client `IHostedService` (`Feeds/RelativeTimeClock`) ticks every 30 seconds so `RelativeTimeText` stays current across both the dashboard and feed detail views.
- The feed site's favicon, if it has one, is shown to the left of the title (`Feeds/FeedFavicon.razor`, via `GET /api/feeds/{id}/favicon`). Nothing is shown when there is none.
- Direct link to drill-down view (`/feeds/{id}`).
- Manual sync button (`Feeds/SyncButton.razor`) using inlined Material Symbols icons in light blue: `sync` when idle (enabled), `hourglass_check` when a sync is scheduled (disabled), a spinning `progress_activity` while syncing (disabled). Hidden or disabled when `Me.FeedLimits.AllowManualSync` is false, when the feed is paused, or while the feed is within `ManualSyncCooldownSeconds` of `LastPolledUtc`. While any feed is not idle, the dashboard re-reads `GET /api/feeds` every 3 seconds so the buttons follow along.
- Responsive card layout: 1 column on smartphones/tablets (`xs`/`sm`/`md`), 2 columns on desktop (`lg+`). Uses the same rounded 3-part card styling as the Feed Detail page (`border-radius: 12px; overflow: hidden`): 3 stacked rows on mobile (`xs`: full-width flush cover image when `imageUrl` is present, bold title + masked URL/stats/errors in the middle, centred horizontal health status pill + sync button on the bottom) transitioning to 3 horizontal columns on `sm+` (flush cover image on the far left when present—or the crisp favicon beside the title when not—content in the middle, and a vertical stack of health status pill + sync button on the far right). Paused feeds carry the `.feed-card-paused` styling (distinct left accent border and subtly muted surface/media). When a host supplies `IClientUiExtensions.FeedCardStatusExtra`, it renders inside each card with parameter `Feed`.

### Toasts
- `Feeds/ToastService` (scoped) and `Feeds/ToastHost` (in `MainLayout`, bottom right on desktop and inset within viewport bounds on smartphones) show a green confirmation for 4 seconds, dismissible via tap or click. Because the host is in the layout, a toast raised just before navigating survives it.
- Messages: "Feed added!" (add modal), "Changes saved" (edit modal), "Feed deleted" (after delete, on the dashboard).

### Add Feed Modal with Live Backfill Preview
- The modal opens with only the Feed URL field. The rest of the form (title, backfill, poll interval, content mode) appears once the feed has been checked:
  - The check runs on blur, on Enter, or from the explicit **Check feed** button (`POST /api/feeds/inspect`), ensuring touch users without a physical keyboard can always trigger inspection. Enter never adds a feed until the form is open.
  - Success opens the form and pre-fills the title from the feed when it is blank.
  - A feed the user already has (`400` on `feedUrl`) shows its error under the URL field and the form stays closed. So does an unreadable feed (`422`) or an unreachable server.
  - If the check itself fails with another server error, the form opens with an empty title ("You can still add it").
  - `POST /api/feeds` repeats the duplicate check, so adding can't create a duplicate either.
- Adding reads the feed before the request returns (the button shows "Adding…" meanwhile), so the new card appears with its article counts and `/feeds/{id}` already lists the articles. The card shows the "sync scheduled" state until the next tick sends them to Instapaper.
- Interactive backfill configuration:
  - Number input: `[ 5 ]`
  - Unit dropdown: `[ Days | Weeks | Months ]`
  - Reactive label: `Import last [ 5 ] [ Months ▾ ] (22 items found)`
- Poll interval selector:
  - Filters options to `Me.FeedLimits.MinPollIntervalMinutes..MaxPollIntervalMinutes` and defaults to `Math.Max(60, MinPollIntervalMinutes)`.
  - When `MinPollIntervalMinutes > 15`, renders any host-provided `PollIntervalNotice` slot (`07-extensibility.md` §5.2) below the selector.
- Content Mode Options:
  - Option 1: Send URL only (Instapaper scrapes webpage).
  - Option 2: Push article content directly from feed.
- Content Warning Banner:
  - Appears dynamically if feed items lack `<content:encoded>` or full HTML tags.
  - Checkbox: "Fall back to URL scrape if full content is missing" (default: checked).

### Feed Article Drill-Down (`/feeds/{id}`)
- Displays a single-column list of rounded article cards (`border-radius: 12px`, spaced vertically) discovered for the feed. Each card adapts between **three horizontal columns on `sm+` displays** and **three stacked rows on mobile (`xs`, `< 600 px`)**:
  1. **Image (far left on `sm+`; full-width top row on `xs`):** When the article has an image URL, displays the image flush with the card edges (no padding around it so the card's corner radius cuts cleanly into the image), centred and cropped via `object-fit: cover; object-position: center`. Bounded by responsive maximum dimensions (`100%` width × `160 px` height on `xs`, `144 px` × `164 px` on `sm`, `184 px` × `220 px` on `md+`, with taller `min-height: 144 px` cards on large displays). Omitted cleanly when the article has no image (or if it fails to load).
  2. **Content (middle column taking majority of the card on `sm+`; second row on `xs`):**
     - First row: Article title in a large bold font (linking to the article URL when present).
     - Second row: Comma-separated article authors (if provided in the RSS/Atom feed), followed by the relative publish date (`RelativeTimeText`).
     - Third row (when present): Up to the first two article categories displayed as outlined pills.
     - Inline retry schedule (`Next try …`) and error messages for retrying/failed articles appear directly beneath so they are readable without hover.
  3. **Status & sync (far-right vertical stack on `sm+`; centred horizontal bottom row on `xs`):**
     - Status badge (`Pushed`, `Pending`, `Retrying (x/3)`, `Failed`, `Skipped`)
     - Touch-sized light-blue `sync` icon button ("Sync this article now") alongside/beneath the status pill for every article not already `Pushed`.
- Clicking/tapping the per-article `sync` button calls `POST /api/feeds/{id}/articles/{articleId}/sync`:
  - While the request runs the icon becomes a spinning `progress_activity` and the button is disabled.
  - `Pushed`: the toast "Article sent to Instapaper".
  - `Pending` (transient failure): an inline notice that Instapaper couldn't take the article now and it will be retried automatically. `Failed`: an inline notice with Instapaper's error.
  - `409` (not connected, or pushes blocked): an inline notice with the server's message.
  - Afterwards the feed header and the article list are reloaded.
- On small (`xs`) screens, the feed header stacks into three clean bands: a slightly larger favicon centred at the top (when present), the centred feed title spanning the full page width beneath it, and the status pill together with the action buttons (`Feeds/SyncButton.razor`, Edit, Delete) on their own row below the title with touch-friendly target sizing and spacing. On wider screens (`sm+`), they align horizontally with clean wrapping. While the feed is not idle the page re-reads it every 3 seconds, and when the sync finishes it reloads the article list too.
- Status filter (All / Pending / Pushed / Failed / Skipped) and pagination, both adapting cleanly on smartphone screens without horizontal overflow.
- `Retrying (x/3)` is shown for `Pending` articles with `RetryCount > 0`, along with the next retry time.
- Edit is an icon button (Material Symbols `edit`) in the header (`Feeds/EditFeedModal.razor`, `PUT /api/feeds/{id}`). The modal changes title, poll interval and content mode (plus the URL-fallback checkbox when pushing content). Poll interval options respect `Me.FeedLimits` (clamping the selected default upward if the feed's stored interval is shorter than `MinPollIntervalMinutes`, and showing any `PollIntervalNotice` slot). Changing the content mode shows "This will only apply to articles synced from now on." Server errors map onto the fields.
- Pause / Resume is an icon button (`pause_circle` / `play_circle`) in the header (`POST /api/feeds/{id}/pause` and `POST /api/feeds/{id}/resume`). Pausing shows the toast "Feed paused"; resuming shows "Feed resumed" (or an inline alert if `409` active-feed limit is reached).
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
- **About card:** links to `/about` for source code and license information.

### About (`/about`)
- `Pages/About.razor`, `[AllowAnonymous]`, reachable from `/settings`, the navigation drawer, and a subtle **About & License** link on `/login` (satisfying AGPL-3.0 §13 remote source availability even before sign-in). Shows a back button to `/settings` when signed in or `/login` when anonymous. When a host registers `IClientUiExtensions.AboutPageOverride` (`07-extensibility.md` §5.2), renders that component instead of the default cards.
- Summarises the project with the running application version (`AppVersion`, populated from `APP_VERSION` in Docker release builds), copyright notice (`Copyright © 2026 User-First Solutions`), and a direct link to the GitHub repository (`https://github.com/GSDan/rss-to-instapaper-blazor`).
- Displays a concise summary of **GNU AGPL-3.0-or-later** (freedom to run/share/modify, network-interaction source disclosure requirement, no warranty) with links to `LICENSE.txt`, `THIRD-PARTY-NOTICES.md`, and the official GNU AGPL-3.0 text.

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
  - A copy button uses the Clipboard API (`wwwroot/js/clipboard.js`). Over plain HTTP, where that API is unavailable, the button says to copy manually from the read-only field (which remains selectable via touch long-press). Both the expiry/generate row and the generated-link/copy row wrap cleanly on narrow screens.
- **Users:** a responsive table of username, role, created date, Instapaper connected (yes/no) and feed count (stacked labeled rows on smartphones). No feed details are shown. When a host supplies `IClientUiExtensions.AdminUsersSectionOverride` (`07-extensibility.md` §5.2), that component replaces this card and `GET /api/admin/users` is skipped.
- **Instapaper OAuth app:**
  - Client ID.
  - Client Secret: write-only. A placeholder shows "Configured – leave blank to keep", and the input is cleared after saving.
  - Public Base URL, with a live preview of the redirect URI to register with Instapaper (wrapping cleanly on narrow screens so long URLs never overflow).
  - Clearing the Client ID turns OAuth off.
  - Server errors are mapped onto the fields.

---

## 3. Responsive Design, Touch Usability & Adaptive Layouts

The web application must provide full functional parity across smartphone-sized screens, tablets, and desktop monitors, and every workflow must be completable without a physical mouse or hardware keyboard.

### 3.1 Supported Viewports & Overflow Rules
- **Viewport range:** Fully usable from small smartphone portrait screens (**320–360 px** CSS width) and smartphone landscape through tablets and desktop displays (`>= 1280 px`), using MudBlazor's standard breakpoints (`xs` < 600 px, `sm` >= 600 px, `md` >= 960 px, `lg` >= 1280 px).
- **Viewport scaling:** Keep `<meta name="viewport" content="width=device-width, initial-scale=1.0" />` without disabling pinch-to-zoom (`user-scalable` must remain enabled).
- **No horizontal viewport overflow:** No route, card, banner, table, form, or open dialog may cause unintended horizontal scrolling of the page at smartphone widths.
- **Long-text wrapping:** Unbroken strings — including masked feed URLs, article titles/links, generated invite URLs, OAuth redirect URIs, and error messages — must wrap cleanly (`overflow-wrap: anywhere` / `word-break: break-word`) or truncate gracefully without pushing or deforming adjacent controls.

### 3.2 Touch-First & Mouse/Keyboard-Free Usability
- **Touch target sizing & spacing:**
  - Every interactive control (buttons, icon buttons, drawer toggle, nav links, checkboxes, radios, selects, pagination items, card links, and dialog actions) must provide a minimum tappable hit area of **44 × 44 CSS px** (preferring MudBlazor's default `Size.Medium` icon buttons over cramped `Size.Small` targets on touch views).
  - Adjacent interactive controls must maintain at least **8 px** of spacing to prevent accidental taps, especially next to destructive actions such as **Delete feed** or **Disconnect**.
- **No hover-only interactions or information:**
  - Essential content, error text, and actions must never depend on `:hover` or HTML `title` tooltips. Hover effects (e.g. card outlines, link underlines, exact-timestamp desktop tooltips) are progressive enhancements only; controls must provide clear tap/active and focus feedback.
- **No physical-keyboard-only workflows:**
  - Every action (submitting forms, inspecting a feed URL, opening/closing menus and dialogs, selecting options, copying links, paginating) must be reachable through explicit on-screen tappable controls. Never require `Enter`, `Escape`, arrow keys, or keyboard shortcuts as the only way to trigger or dismiss any UI state.
- **On-screen keyboard & input ergonomics:**
  - Every input declares appropriate `type`, `inputmode`, and `autocomplete` attributes (`url`, `numeric`, `username`, `current-password`, `new-password`) so mobile devices display the appropriate virtual keyboard and support OS password-manager autofill.
  - Form inputs maintain a font size of at least **16 px** to prevent unwanted browser auto-zoom on focus (e.g. iOS Safari).
  - Dialogs must remain usable when a virtual keyboard shrinks viewport height: constrain dialog height with scrollable `DialogContent`, keep `DialogActions` reachable, and avoid aggressive `AutoFocus` that hides dialog headers or actions on small screens.
  - Copyable outputs (invite links, OAuth redirect URIs) provide an explicit **Copy** action where supported and remain selectable via touch long-press when the Clipboard API is unavailable.
- **Cross-modality accessibility:** Maintain semantic landmarks and headings, `aria-label` on all icon-only controls, `role="alert"` / `role="status"` live announcements, and visible focus indicators so touch, assistive-technology (VoiceOver/TalkBack), and desktop mouse/keyboard users are all supported equally.

### 3.3 Adaptive Layout Rules by Area
- **App Shell (`MainLayout`, `NavMenu`, `CenteredLayout`, overlays):**
  - `MudDrawer` (`DrawerVariant.Responsive`) stays docked on desktop (`md+`) and switches to a temporary overlay drawer on `< md`, starting closed on mobile and closing automatically after selecting a destination so page content is never covered or squashed.
  - `MudAppBar` stays single-row on `xs`: navigation menu toggle, app title (truncating cleanly rather than wrapping into cramped lines), and **Sign out**. Secondary text ("Signed in as `<username>`") is hidden in the top bar on `xs` (`d-none d-sm-flex`) and surfaced in the navigation drawer instead.
  - `CenteredLayout` (`/setup`, `/login`, `/register`) reduces outer margins and paper padding on `xs` so forms fill the readable screen width without squeezing fields.
  - Fixed/floating chrome (app bar, toasts, dialogs, `#blazor-error-ui`) stays within viewport bounds and respects mobile safe-area insets.
- **Page & Card Headers (`Home`, `FeedDetail`):**
  - Dashboard cards (`Home`) share the same rounded 3-part card styling as `FeedDetail` article cards (3 stacked rows on `xs`, 3 horizontal columns on `sm+`), keeping titles, masked URLs, stats, and status/sync controls clean across all screen sizes.
  - On `FeedDetail` at small (`xs`) widths, the favicon renders slightly larger (`44 × 44 px`) and centred at the top (when present), the centred title spans the full width beneath it, and the status pill and action buttons (`Sync`, `Edit`, `Delete`) occupy their own row underneath with touch-friendly sizing and spacing. On `sm+` viewports, they sit horizontally with `flex-wrap` safety.
  - Display headings (`Typo.h4`) scale gracefully on narrow screens to prevent oversized multi-line titles from dominating the viewport.
- **Article Cards & Data Tables (`FeedDetail` articles, `Admin` users):**
  - `FeedDetail` renders articles as a single-column stack of rounded cards: three stacked rows on mobile (`xs` — full-width vertically clipped centred cover image on top, bold title + authors/relative date in the middle, and centred horizontal status pill + touch-sized sync button at the bottom) transitioning to three horizontal columns on `sm+` (flush corner-clipped image on the far left, content in the middle, vertically stacked status + sync on the far right).
  - `Admin` users uses `MudTable` with `Breakpoint="Breakpoint.Sm"` so rows render as stacked, labeled blocks (`DataLabel`) on smartphones instead of squeezing multi-column tables into unreadable slivers or forcing horizontal scrolling.
- **Inline Control Groups, Filters & Pagination:**
  - Multi-control horizontal rows — backfill amount + unit (`AddFeedModal`), invite expiry + generate button and invite URL + copy button (`Admin`), **Resume** + **Disconnect** (`Settings`) — wrap or stack cleanly on `xs` so neither inputs nor buttons are squashed.
  - Standalone filter controls (status `MudSelect` on `FeedDetail`) expand to full/comfortable width on `xs` while remaining compact (`max-width: 12rem`) on `sm+`.
  - Pagination bars wrap/stack the article count summary and `MudPagination` on `xs`, limiting visible sibling/boundary page numbers (`BoundaryCount` / `MiddleCount`) so buttons stay touch-sized and within the viewport.
- **Dialogs (`AddFeedModal`, `EditFeedModal`, Delete confirmation):**
  - Span full width with comfortable viewport margins on `xs` (`FullWidth = true`), scroll internally when content or virtual keyboard height exceeds the viewport, wrap multi-line radio/checkbox labels cleanly, and present clearly separated touch-sized action buttons.
