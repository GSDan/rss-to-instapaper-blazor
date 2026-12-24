# GEMINI.md - Development & Architectural Guidelines

## Project Overview
**RSS-to-Instapaper** is a self-hosted, multi-user .NET Blazor WebAssembly appliance designed for homelab/Docker deployments. It continuously monitors private/public RSS feeds and syncs articles to users' personal Instapaper accounts via the Instapaper API v2 (`https://www.instapaper.com/api/2/bookmarks`).

## Core Tech Stack
- **Target Framework:** .NET 11 STS (`net11.0`)
- **Frontend:** Blazor WebAssembly (hosted via ASP.NET Core Host / BFF pattern) with the MudBlazor component library (no Bootstrap; system fonts, no CDN assets)
- **Backend / Host:** ASP.NET Core Minimal APIs & Background Workers
- **Database / ORM:** SQLite with Entity Framework Core (WAL mode enabled)
- **Encryption:** `Microsoft.AspNetCore.DataProtection` persisted to volume (`/app/data/keys`)
- **Testing:** xUnit, FluentAssertions 7.x (pinned; v8+ is commercially licensed), NSubstitute, Microsoft.EntityFrameworkCore.Sqlite (In-memory)

## Architecture & SDD Rules
1. **Spec Compliance:** Always cross-reference `/specs/` before implementing any models, endpoints, or UI components.
2. **BFF Authentication:** Use cookie-based ASP.NET Core Identity authentication (`SameSite=Lax`, `HttpOnly`). Never store JWTs or tokens in browser `localStorage`.
   - **Anti-forgery:** `ApiAntiforgeryMiddleware` validates `X-XSRF-TOKEN` on every unsafe `/api/*` request, with no exemptions. `GET` endpoints must not change state. Any endpoint that signs a user in or out must set `HttpContext.User` to the new principal and call `antiforgery.IssueRequestToken(httpContext)` before returning. See `specs/01-architecture-srs.md` §2.
   - **Deny-by-default authorization:** a fallback policy requires a signed-in user on every endpoint. Public endpoints need an explicit `.AllowAnonymous()`, and admin endpoints use `.RequireAuthorization(AuthorizationPolicies.Admin)`. Credential-handling endpoints add `.RequireRateLimiting(AuthRateLimiting.PolicyName)`. On the client, pages are `[Authorize]` via `Pages/_Imports.razor` and opt out with `[AllowAnonymous]`.
3. **Strict Tenancy Isolation:** Feeds and feed URLs are strictly private and user-isolated. Never expose one user's feed data to another.
4. **Resilience & Polling:** Background ingestion uses native `BackgroundService` and `PeriodicTimer`. Never block the thread pool. Use bounded channels or controlled concurrency (`Parallel.ForEachAsync` with max degree of 4).
5. **Instapaper Ingestion:** Always target `https://www.instapaper.com/api/2/bookmarks` with a JSON body. Authenticate with `Authorization: Bearer <token>` using the feed owner's decrypted OAuth 2.0 access token (tokens do not expire). Users connect via the OAuth 2.0 authorization code flow (global Client ID/Secret) or by pasting a dashboard-generated access token. Never send the access token to the browser.
6. **Error Handling:** Branch on HTTP status only, never on Instapaper's error `message`. Transient errors (`429`, `5xx`, network) use the persisted backoff policy: initial push + 3 retries (15m / 60m / 240m, with jitter), then `Failed`. `400` fails the article immediately. `401`/`402`/`403` pause all pushes for that user (articles stay `Pending`). Feeds with retrying or failed articles report `Warning`. See `specs/01-architecture-srs.md` §4.
7. Always run `dotnet build --nologo -v quiet` and `dotnet test --nologo -v quiet` to minimise pollution of the conversation history.
8. Always use the native file editing and writing tools (`edit_file` and `write_file`) for modifying source files rather than shell commands.

## Common CLI Commands
- `dotnet build`
- `dotnet test`
- `dotnet run --project src/Server`
- `docker compose up --build -d`

## Project Structure
```
├── CLAUDE.md                   # Claude Code instructions & architecture rules
├── GEMINI.md                   # Gemini / Antigravity instructions & architecture rules
├── README.md                   # Repository overview & setup
├── docker-compose.yml          # Production homelab deployment
├── specs/                      # Spec-Driven Development Specifications
│   ├── 01-architecture-srs.md  # System requirements & host architecture
│   ├── 02-data-models.md       # Entity models, SQLite & EF Core schema
│   ├── 03-api-contracts.md     # Minimal API endpoints & DTO contracts
│   ├── 04-ui-ux-blazor.md      # Blazor WASM screens, routes & state
│   ├── 05-testing-strategy.md  # Unit test suite & validation cases
│   ├── 06-deployment-docker.md # Dockerfile, volume layouts & security
│   └── 07-extensibility.md     # Core library composition, feed limits, outbound network & UI slots
├── src/                        # Source implementation (Client, Client.Core, Server, Server.Core, Shared)
└── tests/                      # xUnit test projects
```
