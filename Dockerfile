FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY global.json ./
COPY src/ ./src/
RUN dotnet publish src/FitnessApp.Server/FitnessApp.Server.csproj -c Release -o /publish \
    --disable-build-servers -m:1 -p:BuildInParallel=false -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS runtime
# Refresh the Ubuntu glibc packages until the upstream image includes the fix for CVE-2026-136270.
RUN apt-get update \
    && apt-get install -y --no-install-recommends --only-upgrade libc6 libc-bin \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc6)" ge 2.39-0ubuntu8.13 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc-bin)" ge 2.39-0ubuntu8.13 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /publish ./
USER $APP_UID
ENTRYPOINT ["dotnet", "FitnessApp.Server.dll"]
