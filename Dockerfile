# storeops MCP server. Build from the repository root:
#   docker build -t storeops .     or     az containerapp up --source . ...
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY Directory.Build.props ./
COPY data/ data/
COPY src/StoreOps.McpServer/ src/StoreOps.McpServer/
RUN dotnet publish src/StoreOps.McpServer/StoreOps.McpServer.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "StoreOps.McpServer.dll"]
