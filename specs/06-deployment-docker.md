# 06 - Deployment & Docker Specification

## 1. Docker Compose Configuration
```yaml
services:
  rss-to-instapaper:
    image: gsdan/rss-to-instapaper:latest
    container_name: rss-to-instapaper
    restart: unless-stopped
    ports:
      # HOST:CONTAINER. To serve on another port, change only the left number (e.g. "9090:8080").
      # The container always listens on 8080 internally; the healthcheck and reverse proxies on the
      # same Docker network keep using 8080.
      - "8080:8080"
    environment:
      - ASPNETCORE_ENVIRONMENT=Production
      - ASPNETCORE_URLS=http://+:8080
      - DOTNET_RUNNING_IN_CONTAINER=true
    volumes:
      # Holds the SQLite database and the key ring that encrypts users' Instapaper tokens.
      # BACK UP ./data/keys: without it, stored tokens can't be decrypted.
      # The container runs as non-root UID 1654, so this folder must be writable by it, or the app
      # fails with "UnauthorizedAccessException: Access to the path '/app/data/keys' is denied".
      # Before first start:  mkdir -p data && sudo chown -R 1654:1654 data
      - ./data:/app/data
    healthcheck:
      test: ["CMD", "curl", "-f", "http://localhost:8080/healthz"]
      interval: 30s
      timeout: 5s
      retries: 3
      start_period: 10s
```

### Optional security settings (environment variables)
None are needed for the standard setup: a reverse proxy on the same Docker network or LAN, using the defaults below.

| Variable | Default | Purpose |
|---|---|---|
| `ReverseProxy__TrustedNetworks__0`, `__1`, … | `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7` (+ loopback, always) | CIDR ranges whose `X-Forwarded-*` headers are trusted. Setting any entry replaces the defaults. Narrow it to the proxy's address or network if untrusted clients can reach port 8080 directly. |
| `Security__AuthRateLimit__PermitLimit` | `10` | Login, bootstrap and registration attempts allowed per client IP per window. |
| `Security__AuthRateLimit__Window` | `00:01:00` | Length of the rate-limit window. |
| `Security__Auth__AllowEmailLogin` | `false` | When `true`, login resolves by email first then username, and bootstrap/invite registration populate `Email` for valid email identifiers (`07-extensibility.md` §2.3). |
| `Security__Auth__RequireUniqueEmail` | `false` | When `true`, enforces unique emails via ASP.NET Core Identity. |
| `Feeds__Limits__MaxActiveFeeds` | *(unset / unlimited)* | Optional cap on non-paused feeds per user (see `07-extensibility.md` §3). |
| `Feeds__Limits__MinPollIntervalMinutes` | `15` | Shortest poll interval users may choose (`15..1440`). |
| `Feeds__Limits__MaxPollIntervalMinutes` | `1440` | Longest poll interval users may choose (`15..1440`). |
| `Feeds__Limits__AllowManualSync` | `true` | Whether manual feed refresh (`POST /api/feeds/{id}/sync`) is enabled. |
| `Feeds__Limits__ManualSyncCooldown` | *(unset / none)* | Optional minimum wait since last poll before manual refresh is accepted (e.g. `00:15:00`). |
| `Feeds__OutboundNetwork__BlockPrivateNetworks` | `false` | When `true`, blocks outbound feed and favicon connections to loopback, private LAN, link-local, and reserved IP ranges (leave `false` if subscribing to LAN feeds). |

## 2. Directory Layout on Host Mount (`./data:/app/data`)
```
/app/data/
├── app.db               # SQLite database file
├── app.db-wal           # SQLite Write-Ahead Log
├── app.db-shm           # SQLite Shared Memory
└── keys/                # DataProtection XML key repository
    └── key-xxxxxxxx.xml
```

## 3. Reverse Proxy Configuration Example (Caddy)
The proxy must set `X-Forwarded-Proto` (so cookies get `Secure` over HTTPS) and `X-Forwarded-For` (so rate limiting sees real client IPs). Caddy's `reverse_proxy` sets both by default; the explicit `header_up` below is kept for clarity. HSTS, if wanted, belongs on the proxy.
```caddyfile
rss.home.internal {
    reverse_proxy rss-to-instapaper:8080 {
        header_up X-Forwarded-Proto {scheme}
    }
}
```
