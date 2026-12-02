# Build context: repository root (see infra/compose.yaml).
FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Terminal.Contracts/Terminal.Contracts.csproj src/Terminal.Contracts/packages.lock.json src/Terminal.Contracts/
COPY src/Terminal.Hosting/Terminal.Hosting.csproj src/Terminal.Hosting/packages.lock.json src/Terminal.Hosting/
COPY src/Terminal.MarketWorker/Terminal.MarketWorker.csproj src/Terminal.MarketWorker/packages.lock.json src/Terminal.MarketWorker/
RUN dotnet restore src/Terminal.MarketWorker/Terminal.MarketWorker.csproj --locked-mode

COPY src/Terminal.Contracts/ src/Terminal.Contracts/
COPY src/Terminal.Hosting/ src/Terminal.Hosting/
COPY src/Terminal.MarketWorker/ src/Terminal.MarketWorker/
RUN dotnet publish src/Terminal.MarketWorker/Terminal.MarketWorker.csproj --configuration Release --no-restore --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS runtime
WORKDIR /app
COPY --from=build /app ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Terminal.MarketWorker.dll"]
