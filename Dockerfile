# syntax=docker/dockerfile:1
#
# Production image for the .NET 10/ASP.NET Core bio-queue-monitor service
# (promoted from the Phase 6 `Dockerfile.dotnet` validation image during the
# Phase 7 cutover — see
# plans/260815-0915-dotnet10-parity-rewrite/phase-07-ci-deployment-cleanup-and-cutover.md).
#
# Multi-stage build/publish, non-root final user, EXPOSE 8080, HEALTHCHECK
# against /healthz.

# Pinned to the exact patch in global.json (rollForward: latestPatch only
# rolls within the same feature band — 10.0.4xx != 10.0.2xx, so the floating
# `10.0` tag is NOT safe here, it can resolve to a newer feature band that
# global.json then refuses to build against).
FROM mcr.microsoft.com/dotnet/sdk:10.0.203 AS build

WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/BioQueueMonitor/BioQueueMonitor.csproj src/BioQueueMonitor/packages.lock.json src/BioQueueMonitor/
RUN dotnet restore src/BioQueueMonitor/BioQueueMonitor.csproj --locked-mode

COPY src/BioQueueMonitor src/BioQueueMonitor
RUN dotnet publish src/BioQueueMonitor/BioQueueMonitor.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0

# The official aspnet image ships a built-in non-root "app" user (UID/GID
# 1654 on the 10.0 tag, exposed via $APP_UID) — no need to `useradd`
# ourselves the way the Python image does.
WORKDIR /app
COPY --from=build /app/publish .

# curl is not present in the runtime-deps base; needed so HEALTHCHECK can
# inspect the JSON body, since /healthz always returns HTTP 200 (status:
# "ok"|"degraded" is in the payload, not the status code — see
# src/BioQueueMonitor/Web/Api/HealthEndpoints.cs) and a plain `curl -f`
# would report healthy even when the DB is unreachable.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true

USER $APP_UID
EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl -fsS http://localhost:8080/healthz | grep -q '"status":"ok"' || exit 1

ENTRYPOINT ["dotnet", "BioQueueMonitor.dll"]
