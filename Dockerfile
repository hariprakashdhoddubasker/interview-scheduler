# syntax=docker/dockerfile:1
#
# Two images from one build:
#   app       the service. The api and the worker both run it; only configuration differs (Outbox:Enabled).
#   migrator  an EF Core migration bundle: applies pending migrations to SQL Server, then exits.
#             Run it as its own step before rolling out a new app version; the app never changes the schema.
#
#   docker build --target app      -t interview-scheduler:<version> .
#   docker build --target migrator -t interview-scheduler-migrator:<version> .

ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG TARGETARCH
WORKDIR /src

# Restore first, from the project files only, so the layer is reused until a dependency changes.
COPY ["dotnet-tools.json", "./"]
COPY ["Interview scheduler/Interview scheduler.csproj", "Interview scheduler/"]
RUN dotnet tool restore \
 && dotnet restore "Interview scheduler/Interview scheduler.csproj" -a "$TARGETARCH"

COPY ["Interview scheduler/", "Interview scheduler/"]

FROM build AS publish
# For one architecture only: the portable output would carry SQLite native libraries for every platform.
RUN dotnet publish "Interview scheduler/Interview scheduler.csproj" \
        --configuration Release --arch "$TARGETARCH" --self-contained false \
        --no-restore -p:UseAppHost=false --output /app

FROM build AS bundle
RUN arch=$([ "$TARGETARCH" = "arm64" ] && echo arm64 || echo x64) \
 && dotnet ef migrations bundle --project "Interview scheduler/Interview scheduler.csproj" \
        --configuration Release --self-contained --target-runtime "linux-$arch" --output /bundle/efbundle

# Chiseled: no shell, no package manager, runs as the non-root "app" user (UID 1654) by default.
# "-extra" adds ICU and time zone data, which SqlClient needs (the app does not run in invariant globalization).
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled-extra AS app
WORKDIR /app
COPY --from=publish /app ./
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0
EXPOSE 8080
# No HEALTHCHECK: the image has no shell or curl by design. Probe /health/live and /health/ready over HTTP from the
# orchestrator (Kubernetes liveness/readiness probes, or the load balancer's health check).
ENTRYPOINT ["dotnet", "InterviewScheduler.dll"]

FROM mcr.microsoft.com/dotnet/runtime-deps:${DOTNET_VERSION}-noble-chiseled-extra AS migrator
WORKDIR /migrator
COPY --from=bundle /bundle/efbundle ./
USER $APP_UID
# The bundle is a single-file app: it extracts itself on start, by default under the user's home directory, which
# is not writable here. /tmp is; with a read-only root filesystem, mount a writable volume there (tmpfs, emptyDir).
ENV DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp
# The connection string comes from Database__ConnectionString, the same setting the app uses (or pass --connection).
ENTRYPOINT ["./efbundle"]
