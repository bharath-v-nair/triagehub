# eHealth Kerala stand-in image (local demo only). Build from the repository root: docker build -f tools/EhealthStandIn/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/EhealthStandIn/ tools/EhealthStandIn/
RUN dotnet publish tools/EhealthStandIn/TriageHub.EhealthStandIn.csproj -c Release -o /app --no-self-contained

# Chiseled: no shell or package manager; runs as the non-root "app" user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "TriageHub.EhealthStandIn.dll"]
