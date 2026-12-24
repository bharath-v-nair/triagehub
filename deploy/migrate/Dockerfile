# Migration image: one EF Core migration bundle per module DbContext, run in order as the owner role
# (ADR 0003: migrations run in the deploy pipeline, never at app start-up). Build from the repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY .config/ .config/
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# The protocol assistant embeds the G.O. 998 transcription (ADR 0031).
COPY docs/sources/go-998-triage-format.md docs/sources/
# The Research module embeds the study results.
COPY analysis/results/ analysis/results/
# The startup project builds the Rules module, which embeds files from rules/.
COPY rules/vendor/json-logic.js rules/vendor/
COPY rules/src/evaluator.js rules/src/
COPY rules/v1/rule-set.json rules/v1/
COPY rules/v2/rule-set.json rules/v2/
COPY rules/golden/v2-cases.json rules/golden/
RUN dotnet tool restore && dotnet restore src/TriageHub.Api/TriageHub.Api.csproj
# The bundles are self-contained, so they must match the runtime image's architecture: BuildKit sets TARGETARCH
# (amd64 on CI, arm64 on Apple silicon; the legacy builder leaves it empty, so fall back to uname). An x64 bundle on an arm64 image dies under emulation (exit 133).
ARG TARGETARCH
# The numeric prefix is the order the bundles run in; add each new module context here.
# The platform schema (receipts, outbox, change feed) lives in BuildingBlocks and comes first.
RUN set -e; \
    case "${TARGETARCH:-$(uname -m)}" in amd64|x86_64) rid=linux-x64 ;; arm64|aarch64) rid=linux-arm64 ;; *) echo "Unsupported architecture" >&2; exit 1 ;; esac; \
    bundle() { dotnet ef migrations bundle --project "src/$1" --startup-project src/TriageHub.Api \
        --context "$2" --configuration Release --self-contained -r "$rid" -o "/bundles/$3"; }; \
    bundle BuildingBlocks PlatformDbContext 05-platform; \
    bundle Modules/Trial TrialDbContext 10-trial; \
    bundle Modules/Identity IdentityDbContext 20-identity; \
    bundle Modules/Registration RegistrationDbContext 25-registration; \
    bundle Modules/Rules RulesDbContext 26-rules; \
    bundle Modules/Triage TriageDbContext 27-triage; \
    bundle Modules/Integration IntegrationDbContext 28-integration; \
    bundle Modules/Ai AiDbContext 29-ai; \
    bundle Modules/Research ResearchDbContext 29-research; \
    bundle Modules/Paper PaperDbContext 29-paper; \
    bundle Modules/Reporting ReportingDbContext 29-reporting; \
    bundle Modules/Handover HandoverDbContext 29-handover; \
    bundle Modules/Audit AuditDbContext 30-audit

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0
COPY --from=build /bundles /bundles
COPY --chmod=755 deploy/migrate/migrate.sh /usr/local/bin/migrate
USER app
ENTRYPOINT ["migrate"]
