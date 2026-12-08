# syntax=docker/dockerfile:1
# =====================================================================
# Breaking B dev container: a single-image tooling environment.
#
# Unprivileged, no Docker socket, no Docker-in-Docker, no host or
# database credentials (ADR 0002). The application and its database run
# in host Docker Compose; tests use disposable databases started by
# scripts/dev/with-test-db.sh inside the test command.
#
# Tools that official dev container features provide are declared in
# devcontainer.json; the rest are installed here, pinned, and verified
# by SHA-256 or by the publisher's signing key. Versions are listed in
# docs/development.md.
# =====================================================================

# mermaid-cli and its dependencies from the committed lock file
# (.devcontainer/mermaid-cli; npm ci checks every package's integrity
# hash), the versions in the image scripts/dev/run-tool.sh and CI use.
# Built in a Node.js stage because the node feature installs after this
# Dockerfile. No install scripts run and puppeteer downloads no browser;
# the browser is installed in the main stage below.
FROM docker.io/library/node:26.14.0-bookworm-slim@sha256:c54438ba7af5c051f986abcbd084d07111a0c442343f3c27941806a4dddcb57c AS mermaid-cli
WORKDIR /opt/mermaid-cli
COPY .devcontainer/mermaid-cli/package.json .devcontainer/mermaid-cli/package-lock.json ./
RUN PUPPETEER_SKIP_DOWNLOAD=true npm ci --omit=dev --ignore-scripts --no-audit --no-fund

# The dev container image. It must stay the last stage: the Dev
# Containers CLI adds the features on top of it.
FROM mcr.microsoft.com/devcontainers/base:3.0.14-noble@sha256:88171bb581e19bbb45db77a16a3a5475e2f9ddce025b044c2e5a69a6a1e24fa1

# The shared pins: install-gitleaks.sh and the pre-commit hook hold the
# gitleaks version, install-host-tools.sh holds kubectl, helm and yq.
# GITLEAKS_VERSION here is checked against both by test-guards.sh.
ARG GITLEAKS_VERSION=8.30.1
ARG SHELLCHECK_VERSION=0.11.0
ARG LYCHEE_VERSION=0.24.2
ARG K6_VERSION=2.4.0
ARG BICEP_VERSION=0.49.2
# PostgreSQL major generally available on Azure Database for PostgreSQL
# Flexible Server, and the pgvector version Azure supports on it.
ARG PG_MAJOR=18
ARG PGVECTOR_VERSION=0.8.7
ARG PGDG_FINGERPRINT=B97B0AFCAA1A47F044F244A07FCC7D46ACCC4CF8
# The chrome-headless-shell version puppeteer 25.16.0 pins (its
# revisions.js), so mermaid-cli renders with the browser it expects.
ARG CHROME_HEADLESS_SHELL_VERSION=156.0.8078.47
ARG TARGETARCH

SHELL ["/bin/bash", "-o", "pipefail", "-c"]

# Distribution packages: the awk implementations the guard tests compare
# (mawk is the default), the Claude Code Bash sandbox prerequisites, jq,
# and poppler-utils, which Claude Code needs to read PDFs (CMS manuals).
RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      bubblewrap busybox ca-certificates curl gawk gnupg jq poppler-utils socat xz-utils \
 && rm -rf /var/lib/apt/lists/*

# PostgreSQL server, client and pgvector for disposable test databases.
# No cluster is created at install time; with-test-db.sh creates one per
# test command in a temporary directory.
RUN install -d /usr/share/postgresql-common/pgdg /etc/postgresql-common \
 && curl -fsSL -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc https://www.postgresql.org/media/keys/ACCC4CF8.asc \
 && fpr="$(gpg --show-keys --with-colons /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc | awk -F: '$1 == "fpr" { print $10; exit }')" \
 && [ "$fpr" = "$PGDG_FINGERPRINT" ] \
 && echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt noble-pgdg main" > /etc/apt/sources.list.d/pgdg.list \
 && echo "create_main_cluster = false" > /etc/postgresql-common/createcluster.conf \
 && apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      "postgresql-${PG_MAJOR}" "postgresql-client-${PG_MAJOR}" "postgresql-${PG_MAJOR}-pgvector=${PGVECTOR_VERSION}-*" \
 && rm -rf /var/lib/apt/lists/*
ENV PATH="/usr/lib/postgresql/${PG_MAJOR}/bin:${PATH}"

# gitleaks, kubectl, helm and yq through the repository's own install
# scripts, so the container uses exactly the host and CI pins and
# checksums (kind is host-only).
COPY scripts/dev/install-gitleaks.sh scripts/dev/install-host-tools.sh /tmp/bb-install/
RUN GITLEAKS_INSTALL_DIR=/usr/local/bin bash /tmp/bb-install/install-gitleaks.sh \
 && INSTALL_DIR=/usr/local/bin bash /tmp/bb-install/install-host-tools.sh kubectl helm yq \
 && rm -rf /tmp/bb-install \
 && [ "$(gitleaks version)" = "${GITLEAKS_VERSION}" ]

# shellcheck, lychee, k6 and Bicep from their GitHub releases, verified against
# the SHA-256 digests on the release pages. The azure-cli feature would
# download Bicep without a checksum, so it is installed here and
# AZURE_BICEP_USE_BINARY_FROM_PATH (devcontainer.json) points `az bicep`
# at it, which also turns off its version check.
RUN case "${TARGETARCH:-amd64}" in \
      amd64) sc_arch=x86_64;  sc_sha=8c3be12b05d5c177a04c29e3c78ce89ac86f1595681cab149b65b97c4e227198; \
             ly_arch=x86_64;  ly_sha=1f4e0ef7f6554a6ed33dd7ac144fb2e1bbed98598e7af973042fc5cd43951c9a; \
             k6_arch=amd64;   k6_sha=5a5ecf23529ccf93135bc7e5b0c1cd5126ecf5f2672e22eed1556a0ab74abb87; \
             bi_arch=x64;     bi_sha=0ab9de90c2493f206f8281bae74f9ee2d5ed3605548dab1adf41fef185e1f7c5 ;; \
      arm64) sc_arch=aarch64; sc_sha=12b331c1d2db6b9eb13cfca64306b1b157a86eb69db83023e261eaa7e7c14588; \
             ly_arch=aarch64; ly_sha=91a7bd65685da41b90ccb9bc867a3d649a7818042dae04ff405e55a25bddee4c; \
             k6_arch=arm64;   k6_sha=7bb415f59d81ad649a86f6da6b3e1bd2e4e64e84909deef13e9bca70608abccb; \
             bi_arch=arm64;   bi_sha=48d8f152bd78c8848a41a07ac2d12b573306d9329fc961a85354a98a95cc275e ;; \
      *) echo "Unsupported architecture: ${TARGETARCH}" >&2; exit 1 ;; \
    esac \
 && tmp="$(mktemp -d)" \
 && curl -fsSL -o "$tmp/sc.tar.xz" "https://github.com/koalaman/shellcheck/releases/download/v${SHELLCHECK_VERSION}/shellcheck-v${SHELLCHECK_VERSION}.linux.${sc_arch}.tar.xz" \
 && echo "${sc_sha}  $tmp/sc.tar.xz" | sha256sum -c - \
 && tar -xJf "$tmp/sc.tar.xz" -C "$tmp" \
 && install -m 0755 "$tmp/shellcheck-v${SHELLCHECK_VERSION}/shellcheck" /usr/local/bin/shellcheck \
 && curl -fsSL -o "$tmp/ly.tar.gz" "https://github.com/lycheeverse/lychee/releases/download/lychee-v${LYCHEE_VERSION}/lychee-${ly_arch}-unknown-linux-gnu.tar.gz" \
 && echo "${ly_sha}  $tmp/ly.tar.gz" | sha256sum -c - \
 && tar -xzf "$tmp/ly.tar.gz" -C "$tmp" \
 && install -m 0755 "$(find "$tmp" -type f -name lychee | head -n 1)" /usr/local/bin/lychee \
 && curl -fsSL -o "$tmp/k6.tar.gz" "https://github.com/grafana/k6/releases/download/v${K6_VERSION}/k6-v${K6_VERSION}-linux-${k6_arch}.tar.gz" \
 && echo "${k6_sha}  $tmp/k6.tar.gz" | sha256sum -c - \
 && tar -xzf "$tmp/k6.tar.gz" -C "$tmp" \
 && install -m 0755 "$tmp/k6-v${K6_VERSION}-linux-${k6_arch}/k6" /usr/local/bin/k6 \
 && curl -fsSL -o "$tmp/bicep" "https://github.com/Azure/bicep/releases/download/v${BICEP_VERSION}/bicep-linux-${bi_arch}" \
 && echo "${bi_sha}  $tmp/bicep" | sha256sum -c - \
 && install -m 0755 "$tmp/bicep" /usr/local/bin/bicep \
 && rm -rf "$tmp"

# Mermaid rendering for the docs checks: Chrome for Testing's
# chrome-headless-shell and the libraries it links against (found with
# ldd on this base image), plus fonts for diagram text. Chrome for
# Testing publishes no checksums; the SHA-256 digests below were computed
# from the official downloads on 2026-12-03. The mmdc wrapper runs the
# mermaid-cli built above with this browser. It passes --no-sandbox, as
# the CI image does: Chrome's own sandbox needs user namespaces, which
# the container does not allow, and it renders only repository Markdown.
RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      fonts-liberation libasound2t64 libatk-bridge2.0-0t64 libatk1.0-0t64 libatspi2.0-0t64 \
      libdbus-1-3 libgbm1 libnspr4 libnss3 libx11-6 libxcb1 libxcomposite1 libxdamage1 \
      libxext6 libxfixes3 libxkbcommon0 libxrandr2 \
 && rm -rf /var/lib/apt/lists/*
RUN case "${TARGETARCH:-amd64}" in \
      amd64) cs_plat=linux64;     cs_sha=0d5acc62c3e213f8c87d3c298d66ffcf9a236d12ea4b9f85318bf85dbc279daa ;; \
      arm64) cs_plat=linux-arm64; cs_sha=955059fa7020d7be85eb503e21339fd4d718f51f5996d3b60633fbf908bda132 ;; \
      *) echo "Unsupported architecture: ${TARGETARCH}" >&2; exit 1 ;; \
    esac \
 && tmp="$(mktemp -d)" \
 && curl -fsSL -o "$tmp/shell.zip" "https://storage.googleapis.com/chrome-for-testing-public/${CHROME_HEADLESS_SHELL_VERSION}/${cs_plat}/chrome-headless-shell-${cs_plat}.zip" \
 && echo "${cs_sha}  $tmp/shell.zip" | sha256sum -c - \
 && busybox unzip -q "$tmp/shell.zip" -d "$tmp" \
 && mv "$tmp/chrome-headless-shell-${cs_plat}" /opt/chrome-headless-shell \
 && chmod -R a+rX /opt/chrome-headless-shell \
 && chmod 0755 /opt/chrome-headless-shell/chrome-headless-shell \
 && rm -rf "$tmp"
COPY --from=mermaid-cli /opt/mermaid-cli /opt/mermaid-cli
COPY .devcontainer/mermaid-cli/puppeteer-config.json /opt/mermaid-cli/
RUN printf '%s\n' '#!/bin/sh' \
      'exec node /opt/mermaid-cli/node_modules/@mermaid-js/mermaid-cli/src/cli.js -p /opt/mermaid-cli/puppeteer-config.json "$@"' \
      >/usr/local/bin/mmdc \
 && chmod 0755 /usr/local/bin/mmdc

# Bash sandbox off and no passwordless sudo, in this container only (ADR 0003).
# The directory is created first: COPY --chmod would also apply 0644 to a
# parent directory it creates, making the file unreadable.
RUN install -d -m 0755 /etc/claude-code
COPY --chown=root:root --chmod=0644 .devcontainer/claude-managed-settings.json /etc/claude-code/managed-settings.json
RUN rm -f /etc/sudoers.d/vscode

# Mount points for the Claude Code and Codex configuration volumes
# (devcontainer.json). Docker gives a new named volume the owner of its
# mount point in the image, so each must exist and belong to the remote
# user; otherwise the volume is root-owned and the sign-in cannot be saved.
RUN install -d -o vscode -g vscode /home/vscode/.claude /home/vscode/.codex
