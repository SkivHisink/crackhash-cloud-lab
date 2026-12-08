# Build context: repository root.  docker build -f src/CrackHash.Checker/Dockerfile -t crackhash-checker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/CrackHash.Checker/CrackHash.Checker.csproj src/CrackHash.Checker/
RUN dotnet restore src/CrackHash.Checker/CrackHash.Checker.csproj
COPY src/CrackHash.Checker/ src/CrackHash.Checker/
RUN dotnet publish src/CrackHash.Checker/CrackHash.Checker.csproj -c Release -o /app --no-restore -p:UseAppHost=false

# The checker drives the cluster with kubectl (apply, scale, exec) and fetches submissions with git.
FROM mcr.microsoft.com/dotnet/runtime:10.0-noble
ARG KUBECTL_VERSION=stable
RUN apt-get update \
 && apt-get install -y --no-install-recommends git ca-certificates curl \
 && if [ "$KUBECTL_VERSION" = "stable" ]; then KUBECTL_VERSION=$(curl -fsSL https://dl.k8s.io/release/stable.txt); fi \
 && curl -fsSLo /usr/local/bin/kubectl "https://dl.k8s.io/release/${KUBECTL_VERSION}/bin/linux/amd64/kubectl" \
 && chmod 0755 /usr/local/bin/kubectl \
 && apt-get purge -y curl && apt-get autoremove -y && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV HOME=/tmp
ENTRYPOINT ["dotnet", "/app/CrackHash.Checker.dll"]
