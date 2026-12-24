# 05 - Testing Strategy & Core Unit Test Plan

## 1. Test Architecture & Standards
- **Test Framework:** xUnit 2.x
- **Assertion Library:** FluentAssertions 7.x (pinned below 8.0; v8+ requires a commercial licence)
- **Mocking:** NSubstitute
- **Database Fixtures:** `Microsoft.Data.Sqlite` in-memory with shared connections
- **Coverage Goal:** >= 85% on domain services, parsing logic, retry algorithms, and encryption.

---

## 2. Core Unit Test Specifications

### Module A: RSS Parsing & Backfill Period Filtering
- **Classes:** `FeedFetcherTests`, `FeedPollerTests`, `BackfillTests`
- **Scenarios:**
  1. `FeedPollerTests.FirstPoll_SkipsItemsOlderThanTheBackfillCutoff_AndQueuesTheRest`: items published before the cutoff are stored as `SkippedBacklog`, the rest as `Pending`. `LaterPolls_QueueNewItemsEvenWhenOld_AndIgnoreKnownOnes` covers polls after the first.
  2. `BackfillTests.Cutoff_SubtractsTheWindowInTheChosenUnit`: theory over `Days`, `Weeks` and `Months`; `Cutoff_Months_ClampsToTheEndOfShorterMonths` covers month-end boundaries. `FeedEndpointsTests.Create_StoresTheFeedForTheCallerAndComputesTheBackfillCutoff` checks the cutoff is stored on create.
  3. `FeedFetcherTests` (`Parse_Rss_*`, `Parse_Atom_*`, `Parse_NonFeed_Throws`, `Parse_DoctypeIsProhibited`): RSS 2.0 and Atom parsing, including `<content:encoded>`, multiple `<author>` / `<dc:creator>` tags (with RFC 2822 name normalization), `<category>` tags, explicit item images (`<media:thumbnail>`, `<media:content>`, `<itunes:image>`, `<image>`, image enclosures), first `<img>` fallback, feed-level image tags, the alternate link and summary.
  4. `FeedPollerTests`: deduplication (`DeduplicationHash_PrefersIdThenLinkThenTitleAndDate_AndIsPerFeed`, `DuplicateItemsInOneFeed_AreStoredOnce`), scheduling (`Poll_SchedulesTheNextPollAndResetsFailures`, `FetchFailure_CountsAFailure_…`) and `ToPlainText_TruncatesTo500`.

### Module B: Content Extraction & Fallback Rules Engine
The rules live in `ArticlePusher` and are tested through it. There is no separate resolver class.
- **Class:** `ArticlePusherTests`
- **Scenarios:**
  1. `UrlOnly_SendsTheUrlTitleAndDescription_WithTheDecryptedToken`: URL-only delivery, including bookmark `author` formatting (`"Author A, Author B (Feed Title)"` when authors exist, or `"Feed Title"` without parentheses when none exist), `image` fallback precedence (article image → feed image → feed favicon → omitted), and `tags` carrying all article categories.
  2. `PreferFeedContent_SendsContent_AndClearsItOnceStored`: `<content:encoded>` HTML is prioritised when present, and the stored body is cleared once pushed.
  3. `PreferFeedContent_WithoutContent_FallsBackToTheUrl_OrFailsWhenFallbackIsOff`: with fallback enabled the article is sent as `UrlScrapeFallback`. With it disabled the article fails (`Failed`, error recorded) instead of throwing.
  4. `ItemWithoutLink_IsSentAsContentWithPrivateSource` and `ItemWithoutLinkOrContent_FailsWithoutCallingInstapaper`.

### Module C: Exponential Backoff & Retry Logic
- **Classes:** `IngestionRetryPolicyTests`, `ArticlePusherTests`
- **Scenarios:**
  1. `IngestionRetryPolicyTests.DelayFor_FollowsTheScheduleWithTenPercentJitter`: delays after failure 1 = 15m, 2 = 60m, 3 = 240m, each within ±10% jitter (jitter source injected for determinism).
  2. `IngestionRetryPolicyTests.HandleTransientFailure_SchedulesRetriesThenFails`: failures 1..3 schedule retries; a transient failure on the 4th attempt (initial push + 3 retries, `RetryCount == 3`) transitions to `Failed`, nullifies `NextRetryUtc` and records the error. `ArticlePusherTests.Transient503_SchedulesARetry_AndKeepsGoing` covers it end to end.
  3. `ArticlePusherTests.Rejected400_WithoutContent_FailsImmediately`: `400` → `Failed` with `RetryCount` unchanged.
  4. `ArticlePusherTests.AccountBlocked_PausesTheUser_AndLeavesTheArticlePending`: `401`/`402`/`403` → article stays `Pending`, retry count not consumed, user `InstapaperBlockedReason` set. `UnreadableToken_PausesTheUser_WithoutCallingInstapaper` covers an undecryptable token.
  5. `ArticlePusherTests.Rejected400_UrlOnlyWithContent_RetriesOnceWithContent`: URL-only `400` with `ContentHtml` present → one immediate re-push as `DirectContent`. `Rejected400_ThenRejectedAgainWithContent_Fails` covers the second rejection.
  6. `ArticlePusherTests.Transient429_StopsTheUsersQueue_AndHonoursRetryAfter`, `OnlyDueArticles_ArePushed`, `UserWithoutAToken_IsSkipped`, `AtMostMaxPushesPerUserPerTick`.
  7. Manual article sync, `ArticlePusherTests.PushNow_*`: any status (`SkippedBacklog`, `Failed`, `Pending`, `Pushed`) is pushed at once regardless of schedule; failed and skipped articles start over with a fresh retry budget while a `Pending` one keeps its count (a transient failure on the 4th attempt fails it); `401` leaves it `Pending` and pauses the user; an unreadable token attempts nothing and pauses the user.
  8. `FeedPollingBackgroundServiceTests`: a tick polls due feeds then pushes (`Tick_PollsDueFeeds_ThenPushesTheNewArticles_AndSkipsFeedsNotDue`), stays `Syncing` for the whole tick, isolates a failing feed, and doesn't push for a blocked user. `FeedHealth_Derive` and `Health_RetryingArticle_IsWarning_AndRecoversWhenPushed` cover health derivation.

### Module D: Secret Encryption & Protection
- **Class:** `TokenEncryptionServiceTests`
- **Scenarios:**
  1. `ProtectAndUnprotect_WithPersistedDataProtection_PreservesExactSecrets`: Validates round-trip encryption/decryption of access tokens and the client secret using `IDataProtector`.

### Module E: Instapaper API Client
- **Class:** `InstapaperBookmarkClientTests` (fake `HttpMessageHandler`)
- **Scenarios:**
  1. `Add_PostsJsonWithBearerToken_OmitsNullFields_AndReturnsTheId`: asserts `Authorization: Bearer`, `Content-Type: application/json`, field mapping (including `author`, `image`, and `tags: [{"name": "..."}]`, with null fields omitted) and that the bookmark id is returned.
  2. `Add_SendsPrivateSourceUnderItsSnakeCaseName`: no link plus content sends `private_source` and `content`, with no `url`.
  3. `Add_SuccessWithUnreadableBody_ReturnsNullId`.
  4. `Add_ClassifiesFailuresByStatusOnly`: theory over `400/404/418 → ArticleRejected`, `401/402/403 → AccountBlocked`, `429/500/503 → Transient`; the error envelope `message` is captured, never used for branching.
  5. `Add_Timeout_IsTransientWithoutAStatus` and `Add_NetworkFailure_IsTransientWithoutAStatus`.
  6. `Add_ReadsRetryAfter`: a `429` exposes `Retry-After`.

### Module F: Instapaper OAuth Connection
The flow is split across `InstapaperOAuthClient` (token exchange, authorize URL) and the endpoints (state cookie, callback), so it is tested in `InstapaperOAuthClientTests` and `InstapaperConnectionTests`.
- **Scenarios:**
  1. `InstapaperConnectionTests.Connect_Configured_RedirectsToInstapaperAndSetsProtectedStateCookie`: `redirect_uri` is built from the configured `PublicBaseUrl`, never from the `Host` header. `InstapaperOAuthClientTests.AuthorizeUrl_EscapesEveryValue` covers URL building.
  2. `InstapaperConnectionTests.Callback_WrongState_IsRejectedWithoutExchange`, `Callback_WithoutPriorConnect_IsRejected`, `Callback_StateIsSingleUse` and `Callback_StateIssuedToAnotherUser_IsRejected`.
  3. `InstapaperOAuthClientTests.Exchange_PostsFormToTokenEndpoint_AndReadsNestedUser`: form fields `client_id`, `client_secret`, `redirect_uri`, `code`; reads `user.id`/`user.username`. `InstapaperConnectionTests.Callback_ValidState_ExchangesCodeStoresEncryptedTokenAndClearsBlock` covers storage and clearing the blocked state.
  4. `InstapaperOAuthClientTests.Exchange_Failure_MapsToKnownReason` (`invalid_grant` / `invalid_client` / `unauthorized_client`) and `InstapaperConnectionTests.Callback_ExchangeFails_RedirectsWithReasonAndStoresNothing`; `Callback_ProviderError_MapsToFixedReason` covers the `error=access_denied` callback.

### Module F2: Instapaper Account Verification & Connection Endpoints
- **Class:** `InstapaperAccountClientTests`: sends `GET /api/2/me` with the Bearer token and reads `id`/`username`/`premium`; the outcome depends on the status only (`200` valid, `401`/`403` rejected, `402`/`429`/`5xx`/`404` unavailable, with a misleading error message ignored); an unreadable `200` body is still valid; network failure is reported, not thrown.
- **Class:** `InstapaperOAuthClientTests`: form-encoded request to `/oauth2/token`, nested/flat user parsing, provider errors mapped to the fixed reason set, configurable base URL, authorize-URL escaping.
- **Class:** `InstapaperConnectionTests` (WebApplicationFactory, Instapaper faked):
  1. Saving a token verifies it first, stores it encrypted with the account id/username, and clears blocked state; rejected tokens give `400` and keep any existing connection; an unreachable Instapaper gives `502` and saves nothing; malformed tokens never reach Instapaper.
  2. Disconnect and resume; they only touch the caller's own account; anonymous gets `401`.
  3. Connect redirects with a protected, HttpOnly `Lax` state cookie (or `not_configured`); the callback stores the encrypted token, and rejects wrong, replayed and other-user state without exchanging; provider errors map to fixed reasons.
- **Class:** `InstapaperFormsTests` (client): the token form model and the callback message mapping (no URL text is echoed).

### Module G: API Integration (WebApplicationFactory + in-memory SQLite)
There is no single `ApiIntegrationTests` class: each scenario lives with the feature it exercises.
- **Scenarios:**
  1. `BootstrapEndpointsTests.Unprovisioned_ApiRoutesReturn428_ExceptBootstrapAndHealthz`.
  2. `BootstrapEndpointsTests.Bootstrap_SecondCall_Returns403`.
  3. `UserManagementTests.RegisterWithToken_ExpiredOrConsumedToken_Returns400`.
  4. Tenancy isolation is tested per route in `FeedEndpointsTests`, each answering `404` and changing nothing: `Get_ReturnsTheFeed_AndHidesItFromOtherUsers`, `Articles_OfSomeoneElsesFeed_Returns404`, `Update_SomeoneElsesFeedOrUnknownFeed_Returns404`, `Delete_SomeoneElsesFeed_Returns404_AndKeepsIt`, `Sync_SomeoneElsesFeedOrUnknownFeed_Returns404`, `Favicon_OfSomeoneElsesFeed_Returns404_WithoutALookup`, `SyncArticle_SomeoneElsesOrUnknownArticle_Returns404_AndChangesNothing`. `List_ReturnsOnlyTheCallersFeeds` covers listing.
  3b. Immediate read on add (`FeedEndpointsTests`): `Create_ReadsTheFeedAtOnce_SoItsArticlesAreListed_ButPushesNothingYet` (pending and skipped articles stored, state `Scheduled`, Instapaper not called), `Create_UnreadableFeed_StillAddsIt_RecordsTheError_AndWaitsAFullIntervalBeforeRetrying` and `Create_RevivingADeletedFeed_ReadsItAgain_WithoutDuplicatingItsHistory`. `TestWebApplicationFactory.FeedFetcher` returns an empty feed by default for this reason.
  3a. Duplicate feeds (`FeedEndpointsTests`): `Create_SameUrlTwice_IsRejectedForTheSameUserOnly`, `Create_TheSameUrlWrittenDifferently_IsStillADuplicate`, `Create_DifferentQueryString_IsADifferentFeed`, `Inspect_AFeedTheCallerAlreadyHas_Returns400OnTheUrl_WithoutFetching` and `Inspect_SomeoneElsesFeedOrADeletedOne_IsNotADuplicate`. The add-feed modal's reveal behaviour lives in the Razor component and is not unit-tested.
  4a. `FeedEndpointsTests.SyncArticle_*` (`POST /api/feeds/{id}/articles/{articleId}/sync`): pushes immediately for a skipped, failed and pushed article and stores the bookmark id; a transient failure reports `Pending` with a retry scheduled; a rejection reports `Failed` and turns the feed to `Warning`; a `401` keeps the article `Pending` and pauses pushes; `409` without credentials or while blocked, with Instapaper not contacted. `QueueRoute_IsGone` checks the old `/queue` route no longer exists.
  5. `AntiforgeryTests.MutatingRequest_WithoutXsrfHeader_IsRejected` (see Module H).
  6. `UserManagementTests.AdminRoutes_NonAdmin_Returns403`.
  7. `HostSmokeTests`: `/healthz`, the `/api/*` `404` catch-all, SPA routes and the Blazor framework files, startup migrations, token encryption wiring and data/key directory creation.
- **Persistence (`AppDbContextTests`):** enums stored as strings, UTC date handling, unique deduplication and invite-hash indexes, cascade and restrict delete behaviour, WAL and busy-timeout pragmas, and migrations matching the model.
- **Test client:** API tests use `CreateBrowserClient()` (tests/Server.Tests/Infrastructure/BrowserClient.cs), which keeps cookies and echoes `XSRF-TOKEN` like the WASM client. Plain `CreateClient()` sends no header and is used only to assert rejections.

### Module H: Anti-Forgery (WebApplicationFactory)
- **Class:** `AntiforgeryTests`
- **Scenarios:**
  1. `ApiGet_IssuesScriptReadableRequestTokenAndHttpOnlyCookieToken`: cookie names and flags per `01-architecture-srs.md` §2.
  2. `NonApiGet_DoesNotIssueTokens`.
  3. `MutatingRequest_WithoutXsrfHeader_IsRejected`: `400` with problem `type` `urn:rss-to-instapaper:antiforgery`, and no side effects.
  4. `MutatingRequest_WithHeaderButNoCookieToken_IsRejected`: a replayed token without the HttpOnly cookie (the CSRF scenario).
  5. `MutatingRequest_WithTokenFromAnotherSession_IsRejected`.
  6. `MutatingRequest_WithTamperedToken_IsRejected`.
  7. `EveryUnsafeMethod_RequiresToken` / `_WithValidToken_IsAccepted`: theory over `POST`/`PUT`/`PATCH`/`DELETE`.
  8. `UnprovisionedGate_AnswersBeforeAntiforgery`: `428` takes precedence over `400`.
  9. `NonJsonBody_WithValidToken_NeverReachesTheHandler`: a form-encoded body gets `404` and has no side effects.
  10. `SignIn_RotatesTokenToTheNewUser`: after `POST /api/bootstrap` the response carries a new token that works immediately, and the pre-sign-in token is rejected.

### Module I: Blazor Client Logic (`tests/Client.Tests`)
UI logic is kept in plain classes so it can be unit-tested with the standard stack (no bUnit). Razor components stay thin.
- **`ProvisioningStateTests`:** queries `GET /api/bootstrap/status`, re-queries while `false`, caches once `true`, `MarkProvisioned` skips the server, and server errors propagate.
- **`SetupModelTests`:** the URL pre-fill and redirect URI preview; `ToRequest` omits the OAuth fields unless the section is on; required/confirm/OAuth pairing/URL rules; all errors reported in one pass (regression); mapping of server error keys to form fields.
- **`ApiProblemTests`:** parses validation problems, recognises the anti-forgery problem type, and falls back to the status line for non-JSON bodies.
- **`ReturnUrlTests`:** open-redirect guard. Local paths are kept; absolute URLs, `//host`, `/\host`, control characters, non-rooted paths and `/login` fall back to `/`. Login URLs round-trip.
- **`ApiAuthenticationStateProviderTests`:** builds the principal (name, role, user id) from `/me`; `401`/`428`/`5xx`/network failures mean anonymous; caches until `Refresh()`; a session-ended signal flips to anonymous without a server call.
- **`SessionExpiryHandlerTests`:** a `401` from API calls ends the session, except from `/api/auth/login` and `/api/auth/me`; other statuses are ignored.
- **`RelativeTimeClockTests`:** the client `IHostedService` ticks periodically, stops cleanly on shutdown, reads `UtcNow` from its `TimeProvider`, and rejects non-positive intervals.
- **`AppVersionTests`:** `AppVersion.Format` strips `+sha` metadata from informational versions and falls back to the assembly version or `"dev"`.

### Module J: Authentication & Transport Security (WebApplicationFactory)
- **Class:** `AuthEndpointsTests`
  1. `Login_ValidCredentials_SignsInAndMeDescribesTheUser`; `Login_IssuesPersistentHttpOnlyLaxCookie`; `Login_UsernameIsTrimmed`.
  2. `Login_WrongPasswordAndUnknownUser_AreIndistinguishable`: same status and problem body.
  3. `Login_MissingFields_Returns400WithFieldErrors`.
  4. `Login_RepeatedFailures_LockTheAccount_EvenForTheRightPassword`; `Login_SuccessResetsTheFailureCount`.
  5. `Login_IssuesTokenForTheSignedInUser_SoTheNextMutationWorks`; `Logout_EndsTheSession_AndIssuesAnAnonymousToken`.
  6. `Logout_Anonymous_Returns401`; `Me_Anonymous_Returns401`; `Me_DeletedUser_Returns401`; `Me_ReportsInstapaperConnectionState`.
  7. `Authorization_IsDenyByDefault` (fallback policy); `AdminPolicy_RequiresTheAdminRole`.
- **Class:** `TransportSecurityTests`. A startup filter sets the socket-level client IP per request.
  1. `ForwardedProtoHttps_FromTrustedProxy_MarksCookiesSecure` / `_FromUntrustedClient_IsIgnored`; `TrustedNetworks_CanBeNarrowedByConfiguration`.
  2. `Login_IsRateLimitedPerClientIp_WithRetryAfter` (partitioned by the forwarded client IP); `Bootstrap_IsRateLimited`.
  3. `EveryResponse_CarriesSecurityHeaders` (SPA, API and `/healthz`).
- **Browser verification:** the setup and login flows have also been driven end-to-end in headless Chrome over the DevTools protocol. This is not yet automated in CI.

### Module K: Users, Invites & Admin (WebApplicationFactory)
- **Class:** `UserManagementTests`
  1. `CreateInvite_AsAdmin_ReturnsOneTimeTokenAndStoresOnlyItsHash`: 256-bit `inv_` token, fragment URL, expiry, and only the hash is stored. `CreateInvite_TokensAreUnique`; `CreateInvite_ExpiryOutOfRange_Returns400` (0, 31).
  2. `Register_ValidInvite_CreatesUserSignsInAndConsumesInvite`: the new user has the `User` role and the invite records `ConsumedByUserId`. `Register_RotatesAntiforgeryToken_SoTheNextMutationWorks`.
  3. `RegisterWithToken_ExpiredOrConsumedToken_Returns400`: consumed, expired and unknown tokens, all on the `inviteToken` key, with no user created.
  4. `Register_ReportsAllFieldErrorsAtOnce`; `Register_UsernameTaken_Returns400_AndLeavesTheInviteUsable` (case-insensitive); `Register_WeakPassword_Returns400_AndLeavesTheInviteUsable`.
  5. `ChangePassword_Valid_ChangesItAndKeepsThisSession`; `ChangePassword_EndsTheUsersOtherSessions` (stamp interval set to zero); wrong-current and weak-new map to their fields; anonymous gets `401`.
  6. `AdminRoutes_NonAdmin_Returns403` (users, settings GET/PUT, invites); `AdminRoutes_Anonymous_Returns401`.
  7. `ListUsers_ReportsFeedCountsWithoutExposingFeeds`: the raw JSON contains no feed titles or URLs.
  8. Settings: a round trip never returns the secret; an omitted secret keeps the stored one; a blank Client ID disables OAuth and clears the secret; invalid combinations return `400` and change nothing.
- **Class:** `UserFormsTests` (client, Module I): `InviteLinks` round-trip and fragment-only parsing; `InviteLinkBuilder` prefers `PublicBaseUrl`; register, change-password and admin-settings form rules; `ServerValidation` field mapping and clear-on-edit.

### Module L: Responsive Layout & Touch Usability Verification
Verified via browser/DevTools device emulation (e.g. headless Chrome over CDP; not yet automated in CI) against the rules in `04-ui-ux-blazor.md` §3 across smartphone portrait (`360×800` and `320×568`), smartphone landscape, tablet (`768×1024`), and desktop (`1280×800`) viewports on every route (`/setup`, `/login`, `/register`, `/`, `/feeds/{id}`, `/settings`, `/about`, `/admin`) and open modal:
1. **No horizontal overflow:** `document.documentElement.scrollWidth <= window.innerWidth` on every route and open modal, including with long feed titles, masked URLs, redirect URIs, invite links, and error messages.
2. **Touch targets & spacing:** All interactive controls (buttons, icon buttons, nav links, drawer toggle, pagination items, dialog actions) meet the `>= 44 × 44 px` hit-area minimum with `>= 8 px` separation between adjacent actions.
3. **Mouse- and hardware-keyboard-free flows:** Every core workflow (setup, login, add/inspect/edit/delete feed, manual feed & article sync, article filtering/pagination, Instapaper connect/disconnect/resume, invite creation/copy, password change, sign out) completes using touch/tap interactions and virtual input alone, with no hover-only errors or essential tooltips.
4. **Adaptive layouts:** Navigation drawer starts closed as a temporary overlay on `< md` and closes after navigation; app bar stays single-row on `xs`; `FeedDetail` renders centred mobile headers and 3-row stacked article cards on `xs` (switching to 3-column horizontal cards on `sm+`) and `Admin` users switches to stacked labeled rows on smartphones; headers, inline control rows, and pagination wrap cleanly without cramped text or deformed controls.

### Module M: Extensibility, Feed Limits, Pausing & Outbound Network Policy
All core tests exercise extension seams with neutral configuration or test-only stub policies (never commercial/domain-specific concepts).
- **Feed limits & pausing (`FeedLimitsTests`, `FeedEndpointsTests`, `FeedPollerTests`, `FeedPollingBackgroundServiceTests`):**
  1. Default `ConfiguredFeedLimitsService` returns unlimited (`MaxActiveFeeds = null`, `15..1440`, `AllowManualSync = true`, `ManualSyncCooldown = null`), and binds `Feeds:Limits` configuration overrides cleanly (clamping invalid bounds).
  2. `GET /api/auth/me` returns the caller's `feedLimits` from `IFeedLimitsService`.
  3. `MaxActiveFeeds` enforcement: `POST /api/feeds` and `POST /api/feeds/inspect` return `409` (`urn:rss-to-instapaper:feed-limit`) once at capacity (without fetching on inspect); reviving a soft-deleted feed also checks `MaxActiveFeeds`; deleting or pausing a feed frees a slot.
  4. `POST /api/feeds/{id}/pause` and `/resume`: pausing excludes the feed from `FeedPollingBackgroundService` polling and background pushes, keeps it visible and editable, and rejects `POST /api/feeds/{id}/sync` with `409`; resuming enforces `MaxActiveFeeds` (`409` when at capacity) and is idempotent when already active; cross-user pause/resume returns `404`.
  5. `MinPollIntervalMinutes` / `MaxPollIntervalMinutes`: `POST /api/feeds` and `PUT /api/feeds/{id}` return `400` on `pollIntervalMinutes` outside the caller's bounds; `FeedPoller` clamps `NextPollUtc` scheduling when an existing feed's stored interval is shorter than the user's current `MinPollIntervalMinutes`.
  6. Manual sync limits: `AllowManualSync == false` returns `403` (`urn:rss-to-instapaper:manual-sync-disabled`); `ManualSyncCooldown` returns `429` (`urn:rss-to-instapaper:manual-sync-cooldown` with `Retry-After`) when `LastPolledUtc` is within the cooldown window and succeeds once elapsed.
- **Outbound network policy (`OutboundNetworkPolicyTests`):**
  1. With `BlockPrivateNetworks == false` (default), loopback test servers remain reachable.
  2. With `BlockPrivateNetworks == true`, private/loopback/link-local/CGNAT/ULA/IPv4-mapped-IPv6 addresses are rejected by the IP validator and `ConnectCallback`, surfacing as `FeedFetchException` in `FeedFetcher` and `null` in `FaviconService`.
- **Client forms & limits (`AddFeedModelTests`, `EditFeedModelTests`):**
  1. Poll interval options filter to `MinPollIntervalMinutes..MaxPollIntervalMinutes` and pick a valid default when `MinPollIntervalMinutes > 60`.
  2. `EditFeedModel` clamps an out-of-range stored poll interval upward into the allowed range.
- **Host composition smoke test:** a minimal host calling `AddRssToInstapaperCore`, overriding `IFeedLimitsService` via DI, and mapping an external non-`/api/*` endpoint verifies `TryAdd*` override precedence and confirms non-`/api/*` routes bypass `ApiAntiforgeryMiddleware` while `/api/*` routes remain protected.
- **Authentication, display name & UI extension seams (`AuthExtensibilityTests`, `ClientUiExtensionsTests`, `SetupModelTests`, `UserFormsTests`):**
  1. Default `AllowEmailLogin == false`: email login returns `401`, username login succeeds, and `GET /api/auth/me` returns `displayName: null`.
  2. `AllowEmailLogin == true`: login resolves by email (case-insensitive) and falls back to username; unknown email, wrong password, and locked account return identical `401` ProblemDetails; bootstrap with an email identifier populates `Email` and sets `EmailConfirmed = true`; invite registration with an email identifier populates `Email`; `RequireUniqueEmail == true` rejects duplicate emails.
  3. `IUserDisplayNameProvider`: default returns `null`; custom DI override populates `MeResponse.DisplayName` (trimmed; whitespace-only becomes `null`).
  4. `ConfigureIdentity` callback is invoked during `AddRssToInstapaperCore` (e.g., adding default token providers and generating a reset token).
  5. `EmptyClientUiExtensions` defaults (`UseEmailLogin == false`, all `Type?` slots `null`), and `SetupModel`/`RegisterModel` validate email identifiers when `UseEmailLogin == true`.
