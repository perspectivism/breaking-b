# The one Breaking B image (ADR 0005). The default command serves the web
# app and API; the other runtime units override it with
# ["dotnet", "BreakingB.Worker.dll", "<command>"].

FROM node:26.14.0-bookworm-slim@sha256:c54438ba7af5c051f986abcbd084d07111a0c442343f3c27941806a4dddcb57c AS web
WORKDIR /src/web
COPY src/web/package.json src/web/package-lock.json ./
RUN npm ci --ignore-scripts
COPY src/web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:b0d2fb5222beaf8dd6501192a8cafbef42a04fcfcc72602ecd4c4e756aacc2fb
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
# The .NET base image sets ENTRYPOINT ["/usr/bin/dotnet"], which Compose
# keeps when a service sets only a command, and Kubernetes when a pod sets
# none. Cleared, so ["dotnet", ...] runs as written, not as "dotnet dotnet
# ...", which fails with exit 155 (no software development kit (SDK)).
ENTRYPOINT []
CMD ["dotnet", "BreakingB.Api.dll"]
