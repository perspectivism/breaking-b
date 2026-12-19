# 0033: Release pipeline and build metadata

- **Status:** Accepted
- **Date:** 2026-12-11
- **Affected scope:** CI-04, CI-10, K8S-04, LIC-07, LIC-08, SEC-05, SEC-13, ING-15; B13, F1, P1

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Verified facts](#verified-facts)
- [Related](#related)

Abbreviations: application programming interface (API), continuous integration (CI), GitHub Container Registry (GHCR), Open Container Initiative (OCI), Secure Hash Algorithm (SHA, a commit's identifier), software bill of materials (SBOM).

## Context and problem statement

An image must name its commit only when nothing else can be in it (LIC-07), and its labels must carry the same values (K8S-04). A release must publish only a commit whose CI, host test included, passed (CI-10), be safe to run again after a partial failure (CI-04), and give Flux a chart it can verify (SEC-13). The tools that scan images, list their packages and sign the chart had to be chosen.

## Considered options

- **Build metadata:** the commit and a dirty flag from `git status`, passed as build arguments; the commit written into the source by `git archive`.
- **Waiting for the host test:** run the release on CI's completion (`workflow_run`); poll CI from the release run; run the host test again in the release run.
- **Scanner and SBOM:** Grype and Syft; another scanner.
- **Chart signature:** cosign 3's default bundle, stored as an OCI referrer; the earlier signature beside the chart, as a tag. The identity Flux requires: the workflow at a version tag; the workflow at `main`.
- **A mapping pack alone:** a new application release; a release of its own.

## Decision outcome

- **The commit comes from `git archive`.** `src/build-metadata.txt` holds a placeholder that `git archive` replaces with the commit (`export-subst`). The image build copies what the file says into `/app/build-metadata.json`, and `BuildInfo` reads only that file. A working tree keeps the placeholder whatever it holds, so `docker build .` and Compose builds are always local builds; a dirty flag from `git status` would trust the build to look at the right tree, and would miss ignored files the context includes. The commit is recorded only when the build is also given it as a revision build argument, and a revision that differs from the snapshot's commit stops the build, so labels never disagree with the file. GitHub's source archives are made by `git archive` too, and anyone may edit one before building it; without the revision argument they are local builds. `scripts/build/image.sh` builds from the snapshot and passes the revision.
- **The release polls CI.** The release pull request's merge starts CI and the release run together; `workflow_run` would run release-please on whatever `main` holds by then, and a second host test doubles an hour of runner time. Publishing waits up to 150 minutes, longer than CI's own time limits allow, for the `ci.yml` run of the commit's push to `main`: every job must pass or be skipped, and the host test job must pass. It stops at the first failed job or at the deadline; a manual run publishes later.
- **Grype and Syft,** each pinned to a release through Anchore's actions, which are pinned to commits. Grype reads the image's packages as Syft does, so the scan and the SBOM list the same things.
- **Flux trusts `release.yml` at `main`.** A keyless certificate names the workflow at the ref of the run that signs. The tag is created with the workflow's own token, which starts no run, so every signing run is a push to `main` or a manual run; the publishing jobs require `main` at the top level of their conditions, and `scripts/build/check-workflows.mjs` checks that Flux's subject and those conditions agree. A manual run may name any tag, so publishing first checks that the tagged commit is on `main` (`scripts/build/on-main.sh`, which compares it with `main`'s SHA, since the bare name would also match a tag called `main`) and waits for the CI of its push to `main`, both with the scripts of the workflow's own revision rather than the tag's, which could replace them; only then does it check out the commit, by SHA. A ruleset keeps release tags from moving.
- **The earlier signature format.** cosign 3 by default stores its signature as a referrer, in a new bundle format. The release signs with `--new-bundle-format=false --use-signing-config=false`, the tag-based format every Flux release verifies, until the format Flux in AKS (Azure Kubernetes Service) reads is checked (open items).
- **Nothing published is replaced.** A rerun reuses the image only if this workflow at `main` attested it and its revision label names the same commit (`scripts/build/reuse-image.sh`; a label alone is whatever the pusher wrote), and the chart only if this workflow at `main` attested it too and it pins the same digest (`scripts/build/reuse-chart.sh`; signing it again vouches for it), and stops if either names something else or lacks that attestation, or if the registry cannot say whether the version exists (anything but its own "not found"). It does not attest the provenance of an image it did not build. It scans the image again, so a fixable vulnerability published since stops it and needs a new release, and its own attestations name the tip of `main` it started from. It signs the chart again, reuses the release's SBOM once this workflow's attestation of it verifies (Syft writes a time and a random namespace into each one) and uploads the assets again, which are then the same bytes while the workflow's tool pins are unchanged (the mapping pack is built with fixed order, mode and timestamps).
- **A release is a draft until it is complete** (added 2026-12-19). release-please creates the release as a draft, with its tag at once (`draft`, `force-tag-creation`), since the next changelog and the gates find releases by tag. The publish job attaches the files and makes the release public in its last step, so GitHub's immutable releases, which take no file after that, can be turned on. A rerun finishes a draft and refuses a public release. A tag that already exists is kept, so publishing stops unless the tagged commit's own manifest names the version. Both the release run and CI find the previous release from the tags, so a release left in draft counts for both.
- **The version tag is public before the attestation verifies.** Pushing by digest and tagging afterwards would leave a rerun unable to tell a verified image from an unverified one. Nothing deploys by tag: the chart and the release's `deploy.sh` name the digest, and only after it verifies.
- **A mapping pack has its own release,** tagged `mapping-pack-v<version>` and marked latest, since instances take the newest release's pack. release-please reads only `v` tags, so it ignores these.

### Consequences

- Good: an image's commit is a fact about its build context, not about the machine that built it.
- Good: nothing reaches GHCR from a commit whose CI, host test included, did not pass.
- Bad: a release whose CI waits long for runners, and so takes over 150 minutes, needs a manual rerun.
- Good: instances that check for the latest mapping pack never find a release without one (ING-15).
- Bad: a release whose publishing failed holds up later ones until a rerun finishes it, since the next release's host test upgrades from it.
- Bad: release-please's versioning, the signature Flux verifies and the publishing steps run for the first time on GitHub; open items list what to check.

## Verified facts

- release-please 17.12.0, which release-please-action 5.0.2 bundles: a release pull request opens only when the changelog has an entry; types missing from `changelog-sections`, or hidden there, add none; `simple` releases update `version.txt` only if it exists; the generic updater replaces the version on lines marked `x-release-please-version` or between `x-release-please-start-version` and `x-release-please-end`; an extra file named by path alone that ends in `.json`, `.yaml`, `.yml`, `.toml` or `.xml` also goes through a structured updater that rewrites it, so `Chart.yaml` is listed with `type: generic` (source at the v17.12.0 tag, retrieved 2026-12-11).
- release-please 17.12.0 creates the tag before the draft release with `force-tag-creation`, and ignores a tag that exists (bundled source of release-please-action 5.0.2); `gh release view`, `upload`, `download` and `edit` find a draft by its tag, and `gh release create` with files uploads them to a draft before making it public (GitHub CLI source; both retrieved 2026-12-19).
- cosign 3.0 turned the new bundle format and the signing configuration on by default, and they can be turned off (cosign `CHANGELOG.md` at v3.1.5, retrieved 2026-12-11).
- Azure's `fluxConfigurations` API takes a commit only together with a branch ([Microsoft.KubernetesConfiguration fluxConfigurations 2025-04-01](https://learn.microsoft.com/azure/templates/microsoft.kubernetesconfiguration/2025-04-01/fluxconfigurations), retrieved 2026-12-11).

## Related

- [0015: Trusting mapping packs, images and secrets](0015-supply-chain.md)
- [Releases](../development.md#releases)
- [Threat model: deployment and supply chain](../security/threat-model.md#deployment-and-supply-chain)
