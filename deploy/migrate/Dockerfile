# Migration image: one EF Core migration bundle per module DbContext, run in order as the owner role
# (ADR 0003: migrations run in the deploy pipeline, never at app start-up). Build from the repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY .config/ .config/
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet tool restore && dotnet restore src/TriageHub.Api/TriageHub.Api.csproj
# The numeric prefix is the order the bundles run in; add each new module context here.
RUN set -e; \
    bundle() { dotnet ef migrations bundle --project "src/Modules/$1" --startup-project src/TriageHub.Api \
        --context "$1DbContext" --configuration Release --self-contained -r linux-x64 -o "/bundles/$2"; }; \
    bundle Trial 10-trial; \
    bundle Identity 20-identity

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0
COPY --from=build /bundles /bundles
COPY --chmod=755 deploy/migrate/migrate.sh /usr/local/bin/migrate
USER app
ENTRYPOINT ["migrate"]
