# RSS to Instapaper Sync Appliance (SDD Project)

A containerized, self-hosted .NET Blazor WebAssembly application designed to ingest personal RSS feeds and push articles directly into Instapaper accounts.

## Key Features
- **Multi-Tenant User Isolation:** Admin-controlled, invite-only user registration.
- **Strict Feed Privacy:** Feeds are 100% private to each user (ideal for tokenized RSS feeds).
- **Flexible Content Delivery:** Push full HTML content directly or let Instapaper scrape the URL, with automatic fallback and content warnings.
- **Configurable Backfill:** Select historical backfill window (`[N] [Days/Weeks/Months]`) on feed creation with real-time item count preview.
- **Robust Background Sync:** Native `BackgroundService` with `PeriodicTimer` and exponential backoff retry semantics.
- **Zero-Config Homelab Deployment:** Single Docker container running ASP.NET Core + Blazor WASM + SQLite with volume-persisted Data Protection encryption keys.

## Installation (Docker Compose)
The image is published on Docker Hub as [`gsdan/rss-to-instapaper`](https://hub.docker.com/r/gsdan/rss-to-instapaper) for `linux/amd64` and `linux/arm64`.

1. Copy [`docker-compose.yml`](docker-compose.yml) to your server.
2. Create the data folder and give the container's user (UID 1654, non-root) ownership of it:
   ```
   mkdir -p data
   sudo chown -R 1654:1654 data
   ```
   Skipping this fails at startup with `UnauthorizedAccessException: Access to the path '/app/data/keys' is denied`.
3. Start it:
   ```
   docker compose pull
   docker compose up -d
   ```
4. Open `http://<server-ip>:8080`.

Notes:
- **Port:** the container always listens on 8080. To use another port on the host, change only the left side of the mapping in the compose file, e.g. `"9090:8080"`.
- **Backups:** `./data` holds the SQLite database and `./data/keys`, the key ring that encrypts users' Instapaper tokens. Back up both; without the keys, stored tokens can't be decrypted.
- **HTTPS:** put a reverse proxy such as Caddy in front (see [06. Deployment & Docker](specs/06-deployment-docker.md)) so cookies get the `Secure` flag.
- **Updating:** `docker compose pull && docker compose up -d`.

### Publishing a new image (maintainers)
Pushing a tag like `v1.2.3` runs `.github/workflows/docker-publish.yml`, which pushes `1.2.3`, `1.2` and `latest` to Docker Hub. It needs the repository secrets `DOCKERHUB_USERNAME` and `DOCKERHUB_TOKEN` (a Docker Hub access token with Read & Write permission).

## Specifications
Refer to the `specs/` directory for full Spec-Driven Development (SDD) documentation:
- [01. Architecture & SRS](specs/01-architecture-srs.md)
- [02. Data Models & Entities](specs/02-data-models.md)
- [03. API & Service Contracts](specs/03-api-contracts.md)
- [04. UI & UX (Blazor WASM)](specs/04-ui-ux-blazor.md)
- [05. Testing Strategy & Unit Tests](specs/05-testing-strategy.md)
- [06. Deployment & Docker](specs/06-deployment-docker.md)
- [07. Extensibility & Host Composition](specs/07-extensibility.md)

## License
Copyright (C) 2026 User-First Solutions.

This project is licensed under the **GNU Affero General Public License v3.0 or later (`AGPL-3.0-or-later`)** — see [LICENSE.txt](LICENSE.txt) for the full license text and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attributions.

You may run, copy, modify, and distribute this software under the terms of the GNU AGPL v3.0, or (at your option) any later version. If you distribute copies or run a modified version accessible to users over a network, you must make the corresponding source code available under the same license. This software is provided as-is, without warranty of any kind.
