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
ADD --chmod=0444 --checksum=sha256:55e73c83b66e38a34484c715325f602f3f5aba6d4db1958541d7244c032546ab https://huggingface.co/AladdinChen/trans-local-speech-models/resolve/035921168a44cf4702e81eed7f3c9094c538323b/models/da/da-whisper-q8.bin?download=true /app/models/ggml-small-danish-q8_0.bin
ADD --chmod=0444 --checksum=sha256:a578d0f0a7a1318588202341d388dc8a4ae7cc608c3f90cb7e9106044a010ddc https://huggingface.co/AladdinChen/trans-local-speech-models/resolve/035921168a44cf4702e81eed7f3c9094c538323b/provenance/da/THIRD_PARTY_NOTICES.md /app/DIARY-SPEECH-MODEL-NOTICES.md
# The generated parent directory must be traversable by the application user.
RUN chmod 0755 /app/models
ENV DiaryDictation__ModelPath=/app/models/ggml-small-danish-q8_0.bin
USER $APP_UID
RUN test -r "$DiaryDictation__ModelPath"
ENTRYPOINT ["dotnet", "FitnessApp.Server.dll"]
