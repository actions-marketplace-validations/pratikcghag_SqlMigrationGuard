FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/ src/
RUN dotnet publish src/SqlMigrationGuard.Cli/SqlMigrationGuard.Cli.csproj -f net10.0 -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "SqlMigrationGuard.Cli.dll", "mcp"]
