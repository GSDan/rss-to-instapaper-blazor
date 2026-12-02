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
- **Class:** `RssFeedParserServiceTests`
- **Scenarios:**
  1. `ParseFeedAsync_WithBackfillFilter_FiltersItemsOlderThanCutoff`: Verifies that items published prior to the computed cutoff date are tagged as `SkippedBacklog`.
  2. `CalculateCutoffDate_ValidInputs_CalculatesAccurateTimestamp`: Tests parameter matrix (`Days`, `Weeks`, `Months`) against expected date boundaries.

### Module B: Content Extraction & Fallback Rules Engine
- **Class:** `ArticlePayloadResolverTests`
- **Scenarios:**
  1. `ResolvePayload_DirectContentPreferred_ReturnsDirectBodyWhenPresent`: Confirms `<content:encoded>` HTML is prioritized when present.
  2. `ResolvePayload_DirectContentPreferredButMissing_FallsBackToUrlWhenEnabled`: Confirms fallback to URL scrape mode when body is absent and fallback is allowed.
  3. `ResolvePayload_DirectContentMissingAndFallbackDisabled_ThrowsValidationException`: Verifies exception/failure behavior when fallback is disabled.

### Module C: Exponential Backoff & Retry Logic
- **Class:** `IngestionRetryPolicyTests`
- **Scenarios:**
  1. `CalculateNextRetryUtc_ComputesExponentialInterval`: Verifies retry delays after failure 1 = 15m, failure 2 = 60m, failure 3 = 240m, each within ±10% jitter (jitter source injected for determinism).
  2. `HandleFailure_ExceedingMaxRetries_TransitionsArticleToPermanentFailedState`: Confirms that a transient failure on the 4th attempt (initial push + 3 retries, `RetryCount == 3`) transitions status to `Failed`, nullifies `NextRetryUtc`, and records the error message.
  3. `HandleFailure_ArticleRejected_FailsImmediatelyWithoutRetry`: `400` → `Failed` with `RetryCount` unchanged.
  4. `HandleFailure_AccountBlocked_KeepsArticlePendingAndBlocksUser`: `401`/`402`/`403` → article stays `Pending`, retry count not consumed, user `InstapaperBlockedReason` set.
  5. `HandleFailure_UrlOnly400WithContentAvailable_RetriesOnceWithContent`: URL-only `400` with `ContentHtml` present → one immediate re-push as `DirectContent`.

### Module D: Secret Encryption & Protection
- **Class:** `TokenEncryptionServiceTests`
- **Scenarios:**
  1. `ProtectAndUnprotect_WithPersistedDataProtection_PreservesExactSecrets`: Validates round-trip encryption/decryption of access tokens and the client secret using `IDataProtector`.

### Module E: Instapaper API Client
- **Class:** `InstapaperClientTests` (fake `HttpMessageHandler`)
- **Scenarios:**
  1. `SaveBookmark_SendsBearerTokenAndJsonPayload`: Asserts `Authorization: Bearer`, `Content-Type: application/json`, and field mapping (`url`, `title`, `description`, `content` only for direct content).
  2. `SaveBookmark_NoLinkWithContent_SendsPrivateSourceInsteadOfUrl`.
  3. `SaveBookmark_Success_ReturnsBookmarkId`.
  4. `SaveBookmark_ErrorStatus_MapsToCategory`: Theory over `400/404 → ArticleRejected`, `401/402/403 → AccountBlocked`, `429/500/503 → Transient`, timeout → `Transient`; error envelope `message` captured, never used for branching.
  5. `SaveBookmark_429WithRetryAfter_ExposesRetryAfter`.

### Module F: Instapaper OAuth Connection
- **Class:** `InstapaperOAuthServiceTests`
- **Scenarios:**
  1. `BuildAuthorizeUrl_UsesConfiguredPublicBaseUrlForRedirectUri`.
  2. `HandleCallback_StateMismatchOrDifferentUser_Rejects`.
  3. `HandleCallback_ValidCode_ExchangesFormEncodedAndStoresEncryptedToken`: Asserts form fields `client_id`, `client_secret`, `redirect_uri`, `code`; stores `user.id`/`user.username`; clears blocked state.
  4. `HandleCallback_TokenEndpointError_ReturnsReasonCode`: `invalid_grant` / `invalid_client` / `unauthorized_client`; `error=access_denied` callback.

### Module F2: Instapaper Account Verification & Connection Endpoints
- **Class:** `InstapaperAccountClientTests`: sends `GET /api/2/me` with the Bearer token and reads `id`/`username`/`premium`; the outcome depends on the status only (`200` valid, `401`/`403` rejected, `402`/`429`/`5xx`/`404` unavailable, with a misleading error message ignored); an unreadable `200` body is still valid; network failure is reported, not thrown.
- **Class:** `InstapaperOAuthClientTests`: form-encoded request to `/oauth2/token`, nested/flat user parsing, provider errors mapped to the fixed reason set, configurable base URL, authorize-URL escaping.
- **Class:** `InstapaperConnectionTests` (WebApplicationFactory, Instapaper faked):
  1. Saving a token verifies it first, stores it encrypted with the account id/username, and clears blocked state; rejected tokens give `400` and keep any existing connection; an unreachable Instapaper gives `502` and saves nothing; malformed tokens never reach Instapaper.
  2. Disconnect and resume; they only touch the caller's own account; anonymous gets `401`.
  3. Connect redirects with a protected, HttpOnly `Lax` state cookie (or `not_configured`); the callback stores the encrypted token, and rejects wrong, replayed and other-user state without exchanging; provider errors map to fixed reasons.
- **Class:** `InstapaperFormsTests` (client): the token form model and the callback message mapping (no URL text is echoed).

### Module G: API Integration (WebApplicationFactory + in-memory SQLite)
- **Class:** `ApiIntegrationTests`
- **Scenarios:**
  1. `Unprovisioned_ApiRoutesReturn428_ExceptBootstrapAndHealthz`.
  2. `Bootstrap_SecondCall_Returns403`.
  3. `RegisterWithToken_ExpiredOrConsumedToken_Returns400`.
  4. `Feeds_OtherUsersFeed_Returns404OnAllRoutes`: Tenancy isolation across GET/PUT/DELETE/articles/sync.
  5. `MutatingRequest_WithoutXsrfHeader_IsRejected` (see Module H).
  6. `AdminRoutes_NonAdmin_Returns403`.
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
