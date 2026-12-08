# Build context: repository root.  docker build -f src/CrackHash.Manager/Dockerfile -t crackhash-manager .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/CrackHash.Core/CrackHash.Core.csproj src/CrackHash.Core/
COPY src/CrackHash.Messaging/CrackHash.Messaging.csproj src/CrackHash.Messaging/
COPY src/CrackHash.Manager/CrackHash.Manager.csproj src/CrackHash.Manager/
RUN dotnet restore src/CrackHash.Manager/CrackHash.Manager.csproj
COPY src/ src/
RUN dotnet publish src/CrackHash.Manager/CrackHash.Manager.csproj -c Release -o /app --no-restore -p:UseAppHost=false

# Chiseled runtime: no shell, no package manager, runs as a non-root user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
ARG VERSION=dev
ARG COMMIT=unknown
ENV CRACKHASH_VERSION=$VERSION \
    CRACKHASH_COMMIT=$COMMIT \
    ASPNETCORE_HTTP_PORTS=8080
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "CrackHash.Manager.dll"]
