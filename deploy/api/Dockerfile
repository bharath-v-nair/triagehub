# API image. Build from the repository root: docker build -f deploy/api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# The protocol assistant embeds the G.O. 998 transcription (ADR 0031).
COPY docs/sources/go-998-triage-format.md docs/sources/
# The Research module embeds the study results.
COPY analysis/results/ analysis/results/
# The Rules module embeds the shared evaluator from rules/ (same bytes the browser runs).
COPY rules/vendor/json-logic.js rules/vendor/
COPY rules/src/evaluator.js rules/src/
COPY rules/v1/rule-set.json rules/v1/
COPY rules/v2/rule-set.json rules/v2/
COPY rules/golden/v2-cases.json rules/golden/
RUN dotnet publish src/TriageHub.Api/TriageHub.Api.csproj -c Release -o /app --no-self-contained

# Chiseled: no shell or package manager; runs as the non-root "app" user.
# "extra" adds tzdata (IST dates for tokens) and ICU.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "TriageHub.Api.dll"]
