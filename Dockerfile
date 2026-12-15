# The one Breaking B image (ADR 0005). The default command serves the web
# app and API; the other runtime units override it with
# ["dotnet", "BreakingB.Worker.dll", "<command>"].

FROM node:26.14.0-bookworm-slim@sha256:c54438ba7af5c051f986abcbd084d07111a0c442343f3c27941806a4dddcb57c AS web
WORKDIR /src/web
COPY src/web/package.json src/web/package-lock.json ./
RUN npm ci --ignore-scripts
COPY src/web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /repo
COPY Directory.Build.props Directory.Packages.props global.json nuget.config .editorconfig LICENSE NOTICE ./
COPY data/ai/ data/ai/
COPY data/documents/ data/documents/
COPY data/glossary/ data/glossary/
COPY data/rules/ data/rules/
COPY data/sources/ data/sources/
COPY src/ src/
RUN dotnet publish src/BreakingB.Worker -c Release -o /app -p:RestoreLockedMode=true \
 && dotnet publish src/BreakingB.Api -c Release -o /app -p:RestoreLockedMode=true
COPY --from=web /src/web/dist/web/browser/ /app/wwwroot/
COPY --from=web /src/web/dist/web/3rdpartylicenses.txt /app/wwwroot/
COPY LICENSE NOTICE /app/
# The commit and source link, only for a build of an exported snapshot
# (LIC-07); scripts/build/image.sh makes one and passes these.
ARG REVISION=""
ARG SOURCE=""
COPY scripts/build/build-metadata.sh /tmp/build-metadata.sh
RUN sh /tmp/build-metadata.sh src/build-metadata.txt "$REVISION" "$SOURCE" > /app/build-metadata.json

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble-chiseled@sha256:9ff147edbb811d8943cef69d05ede5b54f1420e90e3485e2a09150b7ebc0a832
ARG REVISION=""
ARG SOURCE=""
ARG VERSION=""
# Open Container Initiative (OCI) labels (K8S-04); empty for a local build.
LABEL org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.revision="${REVISION}" \
      org.opencontainers.image.source="${SOURCE}" \
      org.opencontainers.image.version="${VERSION}"
WORKDIR /app
COPY --from=build /app/ ./
USER $APP_UID
EXPOSE 8080
# The .NET base image runs everything through ENTRYPOINT ["/usr/bin/dotnet"].
# Cleared, so a command runs as written: Compose, and Kubernetes for a pod
# that sets no command, keep the entrypoint, and ["dotnet", ...] would run
# the launcher on "dotnet", which it reads as a missing SDK command.
ENTRYPOINT []
CMD ["dotnet", "BreakingB.Api.dll"]
