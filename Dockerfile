# syntax=docker/dockerfile:1
#
# thesqlodatamcp gateway image. Build from the repository root:
#
#   docker build -t thesqlodatamcp:local .
#
# Release builds should pin both base images by digest (--build-arg SDK_IMAGE=... --build-arg RUNTIME_IMAGE=...) and
# pass --build-arg VERSION=<release version>; the tags below float within .NET 10.
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0

FROM ${SDK_IMAGE} AS build
ARG VERSION=0.0.0-local
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props NuGet.config ./
COPY src/ src/
RUN dotnet publish src/TheSqlODataMcp.Web/TheSqlODataMcp.Web.csproj \
      -c Release -o /app --no-self-contained -p:UseAppHost=false \
      -p:Version=${VERSION} -p:ContinuousIntegrationBuild=true -v:q -nologo

FROM ${RUNTIME_IMAGE} AS runtime
WORKDIR /app
COPY --from=build /app ./
COPY deploy/sample/ ./sample/
COPY LICENSE THIRD-PARTY-NOTICES.md ./

# The control store (SQLite file, its -wal/-shm files and the <db>.keys master key file) lives on the /data volume.
# The process runs as the image's unprivileged user; nothing else in the image is writable by it.
RUN mkdir -p /data && chown "$APP_UID" /data && chmod 0700 /data
VOLUME /data

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS=http://+:8080 \
    ControlStore__ConnectionString="Data Source=/data/gateway.db" \
    DOTNET_EnableDiagnostics=0

USER $APP_UID
EXPOSE 8080

# Liveness only: /health/ready can be 503 while the gateway waits for its control store or source, which must not restart a healthy process.
HEALTHCHECK --interval=30s --timeout=5s --start-period=40s --retries=3 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/live HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]

ENTRYPOINT ["dotnet", "TheSqlODataMcp.Web.dll"]
