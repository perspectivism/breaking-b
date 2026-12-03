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
ARG TARGETARCH

SHELL ["/bin/bash", "-o", "pipefail", "-c"]

# Distribution packages: the awk implementations the guard tests compare
# (mawk is the default), the Claude Code Bash sandbox prerequisites, jq.
RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      bubblewrap busybox ca-certificates curl gawk gnupg jq socat xz-utils \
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


# Mount point for the Claude Code configuration volume (devcontainer.json).
# Docker gives a new named volume the owner of its mount point in the
# image, so it must exist and belong to the remote user; otherwise the
# volume is root-owned and Claude Code cannot save its sign-in.
RUN install -d -o vscode -g vscode /home/vscode/.claude
