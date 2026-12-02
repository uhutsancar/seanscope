# Build context: repository root (see infra/compose.yaml).
FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Terminal.Contracts/Terminal.Contracts.csproj src/Terminal.Contracts/packages.lock.json src/Terminal.Contracts/
COPY src/Terminal.Hosting/Terminal.Hosting.csproj src/Terminal.Hosting/packages.lock.json src/Terminal.Hosting/
COPY src/Terminal.Modules.Identity/Terminal.Modules.Identity.csproj src/Terminal.Modules.Identity/packages.lock.json src/Terminal.Modules.Identity/
COPY src/Terminal.Modules.MarketRead/Terminal.Modules.MarketRead.csproj src/Terminal.Modules.MarketRead/packages.lock.json src/Terminal.Modules.MarketRead/
COPY src/Terminal.Modules.Workspace/Terminal.Modules.Workspace.csproj src/Terminal.Modules.Workspace/packages.lock.json src/Terminal.Modules.Workspace/
COPY src/Terminal.Modules.PaperTrading/Terminal.Modules.PaperTrading.csproj src/Terminal.Modules.PaperTrading/packages.lock.json src/Terminal.Modules.PaperTrading/
COPY src/Terminal.Modules.Alerts/Terminal.Modules.Alerts.csproj src/Terminal.Modules.Alerts/packages.lock.json src/Terminal.Modules.Alerts/
COPY src/Terminal.Api/Terminal.Api.csproj src/Terminal.Api/packages.lock.json src/Terminal.Api/
RUN dotnet restore src/Terminal.Api/Terminal.Api.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/Terminal.Api/Terminal.Api.csproj --configuration Release --no-restore --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS runtime
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Terminal.Api.dll"]
