# syntax=docker/dockerfile:1.7
# JourneyOS GDS API + worker image (same image; ECS selects the role via Workers__Enabled / the `migrate` verb).
# Reproducible: base images pinned by minor tag here and by digest in CI (release.yml resolves + records digests).
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
COPY nuget.config ./
COPY src/JourneyOS.Api/JourneyOS.Api.csproj src/JourneyOS.Api/
RUN dotnet restore src/JourneyOS.Api/JourneyOS.Api.csproj
COPY src/ src/
RUN dotnet publish src/JourneyOS.Api/JourneyOS.Api.csproj -c Release -o /app --no-restore \
      -p:ContinuousIntegrationBuild=true -p:Deterministic=true -p:DebugType=none \
 && rm -f /app/appsettings.Development.json

FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime
ARG GDS_BUILD_SHA=""
ARG GDS_BUILD_TIME=""
LABEL org.opencontainers.image.title="journeyos-gds-api" \
      org.opencontainers.image.source="https://github.com/Prajwal-sajan/GDS" \
      org.opencontainers.image.revision="${GDS_BUILD_SHA}" \
      org.opencontainers.image.created="${GDS_BUILD_TIME}"
WORKDIR /app
COPY --from=build --chown=root:root --chmod=0555 /app .
# Amazon RDS CA bundle so Npgsql can use SSL Mode=VerifyFull against RDS (Root Certificate=... in the connection string).
# Public trust anchors, not a secret; harmless when the database is not RDS.
ADD --chown=root:root --chmod=0444 https://truststore.pki.rds.amazonaws.com/global/global-bundle.pem /etc/ssl/certs/rds-global-bundle.pem
# Non-root (APP_UID=1654 in the aspnet image). Root filesystem is read-only in ECS; only /tmp is writable.
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_gcServer=0 \
    DOTNET_GCHeapHardLimitPercent=0x4B \
    Logging__Console__FormatterName=json \
    shutdownTimeoutSeconds=45 \
    GDS_BUILD_SHA=${GDS_BUILD_SHA} \
    GDS_BUILD_TIME=${GDS_BUILD_TIME}
EXPOSE 8080
# exec form: dotnet is PID 1's direct child under ECS initProcessEnabled (tini) and receives SIGTERM for graceful drain.
ENTRYPOINT ["dotnet", "JourneyOS.Api.dll"]
