# The hosted demo (step 1.14, ADR 0021): one container for one free Render web service. nginx serves the Angular app and
# forwards /api and /health to the API, /ehealth/ to the eHealth stand-in; the live feed keeps synthetic patients arriving
# at all seven sites. start.sh prepares the database (roles, migrations, seed) on a new commit, then starts the four.
# Build from the repository root: docker build -f deploy/hosted/Dockerfile .  (render.yaml does this on every merge to main)

FROM node:24-alpine AS web
WORKDIR /repo/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY design/tokens/generated/ /repo/design/tokens/generated/
COPY design/src/kit.css /repo/design/src/kit.css
COPY design/src/board.css /repo/design/src/board.css
COPY rules/package.json /repo/rules/package.json
COPY rules/src/ /repo/rules/src/
COPY web/ ./
# The demo's mark: the app then has the start screen and the demo bar, and never locks (ADR 0052). No other image has it.
RUN sed -i 's|<title>|<meta name="triagehub-demo" content="on" />\n    <title>|' src/index.html && HOSTED_DEMO=1 npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet
WORKDIR /source
COPY .config/ .config/
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# The protocol assistant embeds the G.O. 998 transcription (ADR 0031).
COPY docs/sources/go-998-triage-format.md docs/sources/
# The Research module embeds the study results.
COPY analysis/results/ analysis/results/
COPY rules/vendor/json-logic.js rules/vendor/
COPY rules/src/evaluator.js rules/src/
COPY rules/v1/rule-set.json rules/v1/
COPY rules/v2/rule-set.json rules/v2/
COPY rules/golden/v2-cases.json rules/golden/
ARG TARGETARCH
# ReadyToRun: the free instance has 0.1 CPU, so the less the JIT does at start-up the sooner a woken service answers.
# Framework-dependent migration bundles: the runtime is already in the final image (the compose bundles are self-contained).
# Two layers: the API and bundles depend on src/ only, so a change under tools/ rebuilds only the second.
RUN set -e; \
    case "${TARGETARCH:-$(uname -m)}" in amd64|x86_64) rid=linux-x64 ;; arm64|aarch64) rid=linux-arm64 ;; *) echo "Unsupported architecture" >&2; exit 1 ;; esac; \
    echo "$rid" > /rid; \
    dotnet tool restore; \
    dotnet publish src/TriageHub.Api/TriageHub.Api.csproj -c Release -r "$rid" --self-contained false -p:PublishReadyToRun=true -o /out/api; \
    bundle() { dotnet ef migrations bundle --project "src/$1" --startup-project src/TriageHub.Api \
        --context "$2" --configuration Release -r "$rid" -o "/out/bundles/$3"; }; \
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
COPY tools/EhealthStandIn/ tools/EhealthStandIn/
COPY tools/Synthetic/ tools/Synthetic/
RUN set -e; rid="$(cat /rid)"; \
    dotnet publish tools/EhealthStandIn/TriageHub.EhealthStandIn.csproj -c Release -r "$rid" --self-contained false -p:PublishReadyToRun=true -o /out/ehealth; \
    dotnet publish tools/Synthetic/TriageHub.Synthetic.csproj -c Release -r "$rid" --self-contained false -p:PublishReadyToRun=true -o /out/synthetic; \
    dotnet /out/synthetic/TriageHub.Synthetic.dll pilot-b --out /tmp/pilot-b > /dev/null; mkdir -p /out/seed; \
    gzip -9 -c /tmp/pilot-b/data.sql > /out/seed/pilot-b.sql.gz; rm -r /tmp/pilot-b

# Ubuntu (not chiseled): start.sh needs a shell, psql and nginx. tzdata and ICU come with the image (IST token days).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble
RUN apt-get update \
 && apt-get install -y --no-install-recommends nginx postgresql-client \
 && rm -rf /var/lib/apt/lists/* \
 && nginx -V 2>&1 | grep -q http_sub_module && nginx -V 2>&1 | grep -q http_realip_module
COPY --from=dotnet /out/ /opt/triagehub/
COPY --from=web /repo/web/dist/triagehub-web/browser/ /opt/triagehub/web/
COPY deploy/db/seed/dev-seed.sql /opt/triagehub/seed/
COPY deploy/hosted/scrub.sql /opt/triagehub/seed/scrub.sql
COPY deploy/hosted/nginx.conf deploy/hosted/roles.sql /opt/triagehub/hosted/
COPY --chmod=755 deploy/hosted/start.sh /opt/triagehub/hosted/start.sh
# Workstation GC, a smaller heap target: three .NET processes share 512 MB.
ENV DOTNET_gcServer=0 \
    DOTNET_gcConcurrent=0 \
    DOTNET_GCConserveMemory=5 \
    DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp \
    DOTNET_TieredPGO=0 \
    PORT=10000
USER app
EXPOSE 10000
ENTRYPOINT ["/opt/triagehub/hosted/start.sh"]
