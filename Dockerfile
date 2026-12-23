# syntax=docker/dockerfile:1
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
    && apt-get install -y --no-install-recommends libgomp1 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc6)" ge 2.39-0ubuntu8.13 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc-bin)" ge 2.39-0ubuntu8.13 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /publish ./
ADD --chmod=0444 --checksum=sha256:ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-small-q5_1.bin?download=true /app/models/ggml-small-q5_1.bin
# The generated parent directory must be traversable by the application user.
RUN chmod 0755 /app/models
ENV DiaryDictation__ModelPath=/app/models/ggml-small-q5_1.bin
USER $APP_UID
RUN test -r "$DiaryDictation__ModelPath"
ENTRYPOINT ["dotnet", "FitnessApp.Server.dll"]
