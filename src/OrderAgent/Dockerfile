# Order agent container for a Foundry hosted agent. Build from the repository root:
#   docker build -f src/OrderAgent/Dockerfile -t order-agent .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY Directory.Build.props ./
COPY data/ data/
COPY src/OrderAgent/ src/OrderAgent/
RUN dotnet publish src/OrderAgent/OrderAgent.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8088
EXPOSE 8088
ENTRYPOINT ["dotnet", "OrderAgent.dll"]
