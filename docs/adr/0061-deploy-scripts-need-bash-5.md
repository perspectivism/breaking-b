# 0061: The deploy scripts need bash 5

- **Status:** Accepted
- **Date:** 2026-12-22
- **Affected scope:** DEP-01, DEP-04, CI-01

## Context and problem statement

[Decision 0058](0058-deploy-from-your-own-terminal.md) kept `deploy.sh`, `teardown.sh` and `db-connect.sh` working with the bash macOS ships, 3.2, and its BSD tools, and added a macOS job to `ci.yml` that ran their tests with `/bin/bash`. The job's first run reached its 15-minute limit without a result: the tests print a part's output only when that part ends, so the run showed nothing of where it stopped.

Bash 3.2 dates from 2006. GNU publishes patches for the current release only: bash 4.4's last came on 2018-06-01, while bash 5.3's continued into 2026 ([GNU bash patches](https://ftp.gnu.org/gnu/bash/), retrieved 2026-12-22). Bash 5.0 was released on 2019-01-07. Every system the scripts support other than macOS already has bash 5, and macOS users install the Azure CLI and jq with Homebrew anyway.

The macOS job also ran on every push and pull request, and a release waited for it, though the deploy scripts rarely change.

## Considered options

1. **Keep bash 3.2**, and find and fix what stopped the job.
2. **Require bash 4.** It has had no patch since 2018.
3. **Require bash 5 or later**, refuse an older bash with the command that installs a current one, and run the macOS tests only when the deploy scripts change.

## Decision outcome

Chosen: option 3, decided by the maintainer.

- **Scripts:** each script checks its bash version before anything else and, if it is older than 5, stops with the install command: `brew install bash` on macOS. A checkout's scripts and the release assets must still parse in bash 3.2 up to that check.
- **macOS tests:** `deploy-scripts-macos.yml` runs on a push or pull request that changes the deploy scripts, their library, the bundler or the tests, and on request. It runs the tests with Homebrew's bash, so macOS's BSD tools are still covered, and checks that `/bin/bash` gets the install command from each script and release asset.
- **Time limit:** `scripts/test-deploy.sh` stops a part that runs longer than `BB_TEST_PART_SECONDS` (default 300) and names the test it was in. On macOS the parts are divided over three runners, with 600 seconds each: all seven on one ran into the limit.

### Consequences

- Good: the scripts can use current bash, and a Mac user with the system bash is told what to install instead of seeing a parse error.
- Good: CI runs on every push no longer wait for a macOS runner, and neither does a release.
- Bad: macOS users install one more Homebrew package.
- Bad: a release no longer waits for the macOS tests. The macOS workflow runs on every change to the deploy scripts that reaches `main`, and the maintainer checks its result before merging a release pull request.

## Related

- [Deploy to Azure](../deployment/azure.md)
- [Decision 0058: deploy from your own terminal](0058-deploy-from-your-own-terminal.md)
- [Development: continuous integration](../development.md#continuous-integration)
