FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG APP_VERSION=dev
WORKDIR /src

# Restore first so the layer is cached until a project/package file changes
COPY Directory.Build.props Directory.Packages.props ./
COPY src/Shared/*.csproj src/Shared/
COPY src/Client.Core/*.csproj src/Client.Core/
COPY src/Client/*.csproj src/Client/
COPY src/Server.Core/*.csproj src/Server.Core/
COPY src/Server/*.csproj src/Server/
RUN dotnet restore src/Server/RssToInstapaper.Server.csproj

COPY src/ src/
RUN dotnet publish src/Server/RssToInstapaper.Server.csproj -c Release --no-restore -p:InformationalVersion=${APP_VERSION} -p:IncludeSourceRevisionInInformationalVersion=false -o /out

# The Server publish copies the client's index.html with its #[.{fingerprint}] placeholders unresolved.
# Publishing the Client on its own resolves them (fingerprinted script name + import map), so use that copy.
RUN dotnet publish src/Client/RssToInstapaper.Client.csproj -c Release --no-restore -p:InformationalVersion=${APP_VERSION} -p:IncludeSourceRevisionInInformationalVersion=false -o /client-out \
    && cp /client-out/wwwroot/index.html /out/wwwroot/index.html

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
LABEL org.opencontainers.image.title="RSS to Instapaper" \
      org.opencontainers.image.description="Self-hosted, multi-user RSS-to-Instapaper sync appliance" \
      org.opencontainers.image.source="https://github.com/GSDan/rss-to-instapaper-blazor" \
      org.opencontainers.image.licenses="AGPL-3.0-or-later"
WORKDIR /app

# curl is used by the compose healthcheck
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /out .
COPY LICENSE.txt THIRD-PARTY-NOTICES.md ./

# Run as the non-root "app" user built into the aspnet image; it must own the data volume
RUN mkdir -p /app/data && chown -R app:app /app/data
USER app

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
VOLUME /app/data

ENTRYPOINT ["dotnet", "RssToInstapaper.Server.dll"]
