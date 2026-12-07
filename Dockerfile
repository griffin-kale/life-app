# One image for the app and the migrator. Only what production needs goes in:
# no tests, no test doubles, no sample data, no SDK, no shell.
#
# The base images come with a fixed digest from deploy/.env (written by deploy/setup.sh).
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra

FROM ${SDK_IMAGE} AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# Restore first, from the lock files only: a changed dependency cannot slip in unnoticed.
COPY Directory.Build.props ./
COPY src/Life.Web/Life.Web.csproj src/Life.Web/packages.lock.json src/Life.Web/
COPY src/Life.Migrator/Life.Migrator.csproj src/Life.Migrator/packages.lock.json src/Life.Migrator/
RUN dotnet restore src/Life.Web --locked-mode \
 && dotnet restore src/Life.Migrator --locked-mode

COPY src/ src/
RUN dotnet publish src/Life.Web -c Release --no-restore -o /out/web \
 && dotnet publish src/Life.Migrator -c Release --no-restore -o /out/migrator \
 && mkdir /out/keys

FROM ${RUNTIME_IMAGE}
WORKDIR /app
COPY --from=build /out/web ./
COPY --from=build /out/migrator ./migrator/
COPY db/migrations ./db/migrations/
# The volume for the data-protection keys takes over this owner on first use.
COPY --from=build --chown=1654:1654 /out/keys /keys

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
# The chiseled image runs as the unprivileged user "app" (uid 1654) already; stated here on purpose.
USER 1654:1654
ENTRYPOINT ["dotnet", "Life.Web.dll"]
