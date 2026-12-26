# 07 - Extensibility, Limits & Host Composition Specification

RSS to Instapaper is shipped as a standalone self-hosted appliance, and its server and client internals are structured as reusable libraries so custom hosts can embed, configure, or extend the application without forking core code or modifying `AppDbContext` migrations.

All extension seams have zero-config defaults tailored to single-container homelab deployments (unlimited feeds, 15-minute minimum poll interval, unrestricted manual sync, private LAN feeds allowed, no extra UI chrome).

---

## 1. Project & Library Boundaries

```
src/
├── Shared/          # RssToInstapaper.Shared      — DTOs, contracts, shared validation/constants
├── Server.Core/     # RssToInstapaper.Server.Core — ASP.NET Core services, Minimal APIs, EF Core AppDbContext + migrations, ingestion worker, security middleware
├── Client.Core/     # RssToInstapaper.Client.Core — Razor Class Library (RCL): Blazor pages, layouts, MudBlazor components, forms, HTTP handlers, CSS/JS
├── Server/          # RssToInstapaper.Server      — Thin self-hosted ASP.NET Core entry point referencing Server.Core + Client
└── Client/          # RssToInstapaper.Client      — Thin self-hosted Blazor WASM entry point referencing Client.Core
```

- **Migrations ownership:** `AppDbContext`, `DesignTimeDbContextFactory`, and all core EF Core migrations live in `RssToInstapaper.Server.Core`. Custom hosts should store host-specific entities in a **separate `DbContext`** (separate SQLite file or separate migrations history table) rather than altering `AppDbContext`.
- **Static web assets:** Shared CSS, JS modules (`cookies.js`, `clipboard.js`, `crypto-shim.js`), and shared images live in `Client.Core/wwwroot/` and are referenced by host `index.html` files via `_content/RssToInstapaper.Client.Core/...` (while host-specific `index.html`, favicons, and manifests live in the host `Client` project).
- **Self-hosted behaviour unchanged:** `src/Server` and `src/Client` remain the default build and Docker targets (`Dockerfile`, `docker-compose.yml`).

---

## 2. Server Composition & Pipeline Hooks

`RssToInstapaper.Server.Core` exposes explicit composition helpers so `src/Server/Program.cs` and custom hosts assemble the exact same security and routing pipeline:

### 2.1 Service Registration
```csharp
public static IServiceCollection AddRssToInstapaperCore(
    this IServiceCollection services,
    IConfiguration configuration,
    IHostEnvironment environment,
    Action<RssToInstapaperCoreOptions>? configure = null);
```

- Replaceable core policies (`IFeedLimitsService`, `IUserDisplayNameProvider`, `ISystemStateService`, `TimeProvider`) are registered with **`TryAdd*`** so a host can register its own implementation either before calling `AddRssToInstapaperCore` or by replacing the registration afterwards.
- `RssToInstapaperCoreOptions` exposes optional hooks for authentication/Identity composition (see §2.3) and configuring outbound HTTP clients (see §4).
- Configures `HttpJsonOptions` (camelCase + `JsonStringEnumConverter`), ProblemDetails, health checks, Identity, Data Protection, anti-forgery, rate limiting, reverse proxy headers, feeds, and background ingestion.

### 2.2 Middleware & Endpoint Mapping
To let a host insert additional endpoints, migrations, or health checks without duplicating security ordering, pipeline setup is split into three composable calls:

1. `await app.Services.MigrateDatabaseAsync();` — applies core `AppDbContext` migrations. A host runs its own `DbContext` migrations alongside this.
2. `app.UseRssToInstapaperCoreMiddleware();` — registers the core middleware in the exact security order specified in `01-architecture-srs.md` §2:
   - `UseForwardedHeaders` → `SecurityHeadersMiddleware` → `ProvisioningGateMiddleware` → `UseAuthentication` → `UseAuthorization` → `UseRateLimiter` → `ApiAntiforgeryMiddleware`.
3. `app.MapRssToInstapaperCoreEndpoints();` — maps static assets, `/healthz`, and all core `/api/*` endpoint groups.
4. *(Host maps any custom endpoints here.)*
5. `app.MapRssToInstapaperFallback();` — maps the `/api/{**path}` `404` catch-all and `MapFallbackToFile("index.html").AllowAnonymous()`.

**Anti-forgery boundary for external machine-to-machine endpoints:**
- `ApiAntiforgeryMiddleware` validates `X-XSRF-TOKEN` on every unsafe (`POST`/`PUT`/`PATCH`/`DELETE`) request under `/api/*`, with no per-endpoint exemptions (`01-architecture-srs.md` §2).
- Custom browser-called API endpoints under `/api/*` automatically inherit this protection (plus the deny-by-default authorization fallback policy).
- Custom machine-to-machine callbacks (such as signed third-party webhooks that cannot carry browser CSRF cookies) must be mounted **outside `/api/*`** (e.g., `/webhooks/*`) with `.AllowAnonymous()` and their own cryptographic signature verification.

### 2.3 Authentication & User Display Name Seams
`AppDbContext` inherits ASP.NET Core Identity's `IdentityUser<Guid>`, which already includes `Email`, `NormalizedEmail`, and `EmailConfirmed` columns. No schema changes or extra EF Core migrations are required.

**`AuthOptions` (`Security:Auth`):**
```csharp
namespace RssToInstapaper.Server.Identity;

public sealed class AuthOptions
{
    public const string SectionName = "Security:Auth";

    /// <summary>When true, login resolves users by email first and falls back to username; bootstrap and invite registration populate Email for valid email identifiers.</summary>
    public bool AllowEmailLogin { get; set; } = false;

    /// <summary>Forwarded to IdentityOptions.User.RequireUniqueEmail.</summary>
    public bool RequireUniqueEmail { get; set; } = false;
}
```
- `RssToInstapaperCoreOptions` exposes:
  - `public Action<AuthOptions>? ConfigureAuth { get; set; }`
  - `public Action<IdentityBuilder>? ConfigureIdentity { get; set; }` — invoked on the `IdentityBuilder` returned after `.AddEntityFrameworkStores<AppDbContext>().AddSignInManager().AddClaimsPrincipalFactory<AppUserClaimsPrincipalFactory>()`, allowing a custom host to attach token providers (e.g. `.AddDefaultTokenProviders()`) or customize Identity cleanly.
- When `AllowEmailLogin == true`:
  - `POST /api/auth/login` resolves the user with `FindByEmailAsync(identifier)` first and falls back to `FindByNameAsync(identifier)`, preserving constant-time dummy PBKDF2 hashing and identical `401` anti-enumeration responses.
  - `POST /api/bootstrap` populates `Email` alongside `UserName` and sets `EmailConfirmed = true` when the submitted identifier is a valid email address, so a host enforcing confirmed email never locks out the initial admin.
  - `POST /api/auth/register-with-token` populates `Email` alongside `UserName` when the submitted identifier is a valid email address.
- When `AllowEmailLogin == false` (default), login resolves by `FindByNameAsync` only and bootstrap/invite registration leaves `Email` untouched.

**`IUserDisplayNameProvider`:**
```csharp
namespace RssToInstapaper.Server.Identity;

public interface IUserDisplayNameProvider
{
    Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken ct);
}
```
- Default `NullUserDisplayNameProvider` returns `null` (registered via `TryAddScoped`).
- `GET /api/auth/me` populates `MeResponse.DisplayName` (trimmed; blank becomes `null`). The client renders `DisplayName` when present, falling back to the Identity username.

---

## 3. Feed Limits Policy (`IFeedLimitsService`)

### 3.1 Contract
```csharp
namespace RssToInstapaper.Server.Feeds;

public sealed record UserFeedLimits(
    int? MaxActiveFeeds,
    int MinPollIntervalMinutes,
    int MaxPollIntervalMinutes,
    bool AllowManualSync,
    TimeSpan? ManualSyncCooldown)
{
    public static readonly UserFeedLimits Unlimited = new(
        MaxActiveFeeds: null,
        MinPollIntervalMinutes: FeedSubscription.MinPollIntervalMinutes, // 15
        MaxPollIntervalMinutes: FeedSubscription.MaxPollIntervalMinutes, // 1440
        AllowManualSync: true,
        ManualSyncCooldown: null);
}

public interface IFeedLimitsService
{
    Task<UserFeedLimits> GetLimitsAsync(Guid userId, CancellationToken ct);
}
```

- `MinPollIntervalMinutes` and `MaxPollIntervalMinutes` are clamped internally to the system bounds (`15..1440`, with `Min <= Max`).
- `ManualSyncCooldown` is ignored when `AllowManualSync == false`. Non-positive values are treated as `null` (no cooldown).

### 3.2 Default Implementation & Self-Hosted Configuration
The default `ConfiguredFeedLimitsService` (registered via `TryAddScoped<IFeedLimitsService, ConfiguredFeedLimitsService>()`) binds `Feeds:Limits` (`FeedLimitsOptions`) from `appsettings.json` / environment variables:

| Key | Type | Default | Description |
|---|---|---|---|
| `Feeds:Limits:MaxActiveFeeds` | `int?` | `null` | Maximum non-paused, non-deleted feeds per user (`null` = unlimited). |
| `Feeds:Limits:MinPollIntervalMinutes` | `int` | `15` | Shortest poll interval a user may select (`15..1440`). |
| `Feeds:Limits:MaxPollIntervalMinutes` | `int` | `1440` | Longest poll interval a user may select (`15..1440`). |
| `Feeds:Limits:AllowManualSync` | `bool` | `true` | Whether `POST /api/feeds/{id}/sync` is permitted. |
| `Feeds:Limits:ManualSyncCooldown` | `TimeSpan?` | `null` | Minimum time since `LastPolledUtc` before `POST /api/feeds/{id}/sync` is accepted. |

A custom host that wants per-user limits simply registers its own `IFeedLimitsService` implementation.

### 3.3 Enforcement Matrix
An **active feed** is a `FeedSubscription` owned by the user where `DeletedUtc == null && !IsPaused`.

| Operation | Enforcement Rule | Failure Response |
|---|---|---|
| `POST /api/feeds/inspect` | If `MaxActiveFeeds` is set and `activeCount >= MaxActiveFeeds`, reject **before** fetching the remote feed URL. | `409 Conflict` (`ProblemDetails`, `type: "urn:rss-to-instapaper:feed-limit"`). |
| `POST /api/feeds` (new feed **and** soft-delete revival) | Validate `PollIntervalMinutes` is within `[MinPollIntervalMinutes, MaxPollIntervalMinutes]`. Check `activeCount < MaxActiveFeeds` atomically with insertion/revival (inside a transaction / serialized per user so concurrent requests cannot exceed the cap). Reviving a soft-deleted feed sets `IsPaused = false` and counts as activating a feed. | Interval invalid: `400 Bad Request` (`ValidationProblemDetails` on `pollIntervalMinutes`). Cap reached: `409 Conflict` (`type: "urn:rss-to-instapaper:feed-limit"`). |
| `PUT /api/feeds/{id}` | Validate `PollIntervalMinutes` is within `[MinPollIntervalMinutes, MaxPollIntervalMinutes]`. | `400 Bad Request` (`ValidationProblemDetails` on `pollIntervalMinutes`). |
| `POST /api/feeds/{id}/pause` | Sets `IsPaused = true`. Always allowed (idempotent). | `200 OK` (`FeedSummaryDto`). |
| `POST /api/feeds/{id}/resume` | If currently paused and `MaxActiveFeeds` is set, check `activeCount < MaxActiveFeeds` atomically before setting `IsPaused = false`. | Cap reached: `409 Conflict` (`type: "urn:rss-to-instapaper:feed-limit"`). |
| `POST /api/feeds/{id}/sync` | 1. Reject if `feed.IsPaused` (`409`).<br>2. Reject if `!limits.AllowManualSync` (`403`).<br>3. If `ManualSyncCooldown` is set and `feed.LastPolledUtc` is within `now - cooldown`, reject (`429` with `Retry-After` in whole seconds).<br>*(No-op `202` still applies if already syncing or scheduled.)* | Paused: `409 Conflict`.<br>Disabled: `403 Forbidden` (`type: "urn:rss-to-instapaper:manual-sync-disabled"`).<br>Cooldown: `429 Too Many Requests` (`type: "urn:rss-to-instapaper:manual-sync-cooldown"`, `Retry-After`). |
| Background polling (`FeedPoller` & `FeedPollingBackgroundService`) | 1. Skip feeds where `IsPaused == true` for both polling and scheduled article pushing.<br>2. When scheduling `NextPollUtc` in `FeedPoller`, clamp the effective interval: `Math.Max(feed.PollIntervalMinutes, limits.MinPollIntervalMinutes)` (and `Math.Min(..., limits.MaxPollIntervalMinutes)`). Existing feeds created under a looser limit automatically slow down without mutating the user's saved preference. | N/A |

Shared problem type constants live in `RssToInstapaper.Shared.Contracts.FeedLimitContract`:
- `FeedLimitProblemType = "urn:rss-to-instapaper:feed-limit"`
- `ManualSyncDisabledProblemType = "urn:rss-to-instapaper:manual-sync-disabled"`
- `ManualSyncCooldownProblemType = "urn:rss-to-instapaper:manual-sync-cooldown"`

### 3.4 Client Visibility (`MeResponse`)
`GET /api/auth/me` includes `feedLimits` (`FeedLimitsDto`) populated via `IFeedLimitsService.GetLimitsAsync`:

```csharp
public sealed record FeedLimitsDto
{
    public int? MaxActiveFeeds { get; init; }
    public int MinPollIntervalMinutes { get; init; } = 15;
    public int MaxPollIntervalMinutes { get; init; } = 1440;
    public bool AllowManualSync { get; init; } = true;
    public int? ManualSyncCooldownSeconds { get; init; }
}
```

---

## 4. Outbound Network Policy (SSRF Hardening Seam)

Homelab deployments may legitimately subscribe to feeds on a private LAN (e.g. `http://192.168.1.50:1200/...`), so private-network blocking is **off by default** and configurable for untrusted multi-tenant hosts.

### 4.1 Configuration (`Feeds:OutboundNetwork`)
```csharp
public sealed class OutboundNetworkOptions
{
    public const string SectionName = "Feeds:OutboundNetwork";

    /// <summary>When true, outbound feed and favicon requests refuse private, loopback, link-local, and reserved IP ranges.</summary>
    public bool BlockPrivateNetworks { get; set; } = false;
}
```

When `BlockPrivateNetworks == true`:
- Applies to both `IFeedFetcher` and `IFaviconService` `HttpClient` registrations.
- Enforced inside a custom `SocketsHttpHandler.ConnectCallback` (not only on the initial URL string):
  1. Resolves the target host's DNS records once per connection attempt.
  2. Rejects any resolved IPv4/IPv6 address (including IPv4-mapped IPv6 addresses) in:
     - Loopback (`127.0.0.0/8`, `::1`)
     - Private / RFC 1918 (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`)
     - Link-local / cloud metadata (`169.254.0.0/16`, `fe80::/10`)
     - Shared / CGNAT (`100.64.0.0/10`)
     - IPv6 Unique Local (`fc00::/7`)
     - Unspecified / multicast / broadcast / reserved (`0.0.0.0/8`, `::`, `224.0.0.0/4`, `ff00::/8`, `240.0.0.0/4`)
  3. Connects the socket directly to the validated `IPAddress`, preventing DNS rebinding.
  4. Because `ConnectCallback` executes on every TCP connection—including HTTP redirects—redirects to internal addresses are blocked automatically. Redirects to non-`http`/`https` schemes are also rejected.
- Blocked connections surface cleanly as `FeedFetchException` ("The feed address is not allowed.") in `FeedFetcher` and `null` (not found) in `FaviconService`.

### 4.2 Custom `HttpClient` Hook
`RssToInstapaperCoreOptions` exposes:
```csharp
public Action<IHttpClientBuilder>? ConfigureFeedFetcherHttpClient { get; set; }
public Action<IHttpClientBuilder>? ConfigureFaviconHttpClient { get; set; }
```
This allows a custom host to attach delegating handlers, proxy configuration, or custom headers without replacing `IFeedFetcher` or `IFaviconService`.

---

## 5. Client Composition & UI Extension Slots (`Client.Core`)

### 5.1 Service Registration & Routing
```csharp
public static IServiceCollection AddRssToInstapaperClient(
    this IServiceCollection services,
    Uri baseAddress);
```
- Registers `AuthSession`, the `HttpClient` pipeline (`AntiforgeryHandler` → `SessionExpiryHandler`), MudBlazor, `ProvisioningState`, `ToastService`, `RelativeTimeClock`, authorization, and `ApiAuthenticationStateProvider`.
- Registers `IClientUiExtensions` via `TryAddSingleton<IClientUiExtensions, EmptyClientUiExtensions>()`.
- `App.razor` in `Client.Core` accepts `[Parameter] public IEnumerable<Assembly>? AdditionalAssemblies { get; set; }` and forwards it to `<Router AppAssembly="@typeof(App).Assembly" AdditionalAssemblies="AdditionalAssemblies">`, allowing host projects to add routes (e.g., extra settings or management pages) without modifying `Client.Core`.

### 5.2 UI Extension Slots (`IClientUiExtensions`)
Each `Type?` slot is a nullable Razor component type rendered via `<DynamicComponent Type="..." />` only when non-null. In the self-hosted client, `UseEmailLogin` is `false` and every `Type?` property returns `null`.

| Property | Host Location | Purpose |
|---|---|---|
| `UseEmailLogin` (`bool`) | `Login.razor`, `Setup.razor`, `Register.razor` | When `true`, labels identifier fields `"Email"` with `InputType.Email`, `InputMode.email`, `autocomplete="email"`, and email-appropriate validation/error text while keeping existing JSON contract property names unchanged. |
| `MainBannerExtra` (`Type?`) | `MainLayout.razor` (inside `<AuthorizeView>`, adjacent to `<InstapaperBanner />`) | Global banner shown across signed-in pages. |
| `NavMenuExtra` (`Type?`) | `NavMenu.razor` (inside `<AuthorizeView>`) | Extra navigation links for signed-in users. |
| `SettingsExtra` (`Type?`) | `Settings.razor` (above or below existing cards) | Additional personal settings card(s). |
| `DashboardLimitNotice` (`Type?`) | `Home.razor` (shown when `MaxActiveFeeds` is configured) | Contextual banner/action next to or below the active-feed limit indicator. |
| `FeedCardStatusExtra` (`Type?`) | `Home.razor` (inside each feed card) | Per-feed contextual status/notice rendered with `Parameters = new Dictionary<string, object> { ["Feed"] = feed }`. |
| `PollIntervalNotice` (`Type?`) | `AddFeedModal.razor` & `EditFeedModal.razor` (shown when `MinPollIntervalMinutes > 15`) | Contextual helper/action beneath the poll interval selector explaining why faster intervals are unavailable. |
| `LoginFooterExtra` (`Type?`) | `Login.razor` (below the login form) | Extra links/actions on the sign-in screen. |
| `AdminUsersSectionOverride` (`Type?`) | `Admin.razor` (replaces default Users card) | Replaces the default Users card and skips calling `GET /api/admin/users`. |
| `AdminExtra` (`Type?`) | `Admin.razor` (below existing admin sections) | Additional admin management card(s). |
| `AboutPageOverride` (`Type?`) | `About.razor` (replaces default body when non-null) | Allows a custom host to supply its own About/legal/attribution view at `/about` without causing a duplicate `@page "/about"` route conflict. |
| `AnonymousHomeOverride` (`Type?`) | `App.razor` (inside `<AuthorizeRouteView><NotAuthorized>` for `Pages.Home`) | Renders a public landing page at `/` for unauthenticated visitors while keeping `/` as the authenticated Dashboard for signed-in users; defaults to `null` (redirects to `/login`). |
