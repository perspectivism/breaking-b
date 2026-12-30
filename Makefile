# The commands CI runs, for local use. Run from the repository root.
.DEFAULT_GOAL := help
.PHONY: budgets build check docs format help infra licensed licenses lint screenshots setup test testbrowser testrest testscripts

PRETTIER := src/web/node_modules/.bin/prettier

# Every built .NET test project but the browser tests, for testrest.
OTHER_TESTS := $(filter-out tests/BreakingB.Web.Tests,$(wildcard tests/BreakingB.*.Tests))
OTHER_TEST_FILES := $(foreach project,$(OTHER_TESTS),$(project)/bin/Debug/net10.0/$(notdir $(project)).dll)
empty :=
space := $(empty) $(empty)

help: ## List the targets
	@if [ -t 1 ] && [ -z "$$NO_COLOR" ] && [ "$${TERM:-dumb}" != dumb ]; then key=$$(printf '\033[1;36m') off=$$(printf '\033[0m'); fi; \
	sed -n 's/^\([a-z]*\):.*## /\1\t/p' $(MAKEFILE_LIST) | expand -t 12 | sed "s/^[a-z]*/$$key&$$off/"

setup: ## Install the locked dependencies
	dotnet restore --locked-mode
	npm --prefix src/web ci --ignore-scripts

build: ## Build everything, warnings as errors
	dotnet build
	npm --prefix src/web run build

test: ## Run every test
	scripts/dev/with-test-db.sh dotnet test
	$(MAKE) testscripts

testbrowser: ## Run one share of the browser tests, as CI does (after build): SHARE=1/3
	scripts/build/test-browser.sh $(SHARE)

testrest: ## Run every test but the browser tests (after build)
	ls $(OTHER_TEST_FILES)
	scripts/dev/with-test-db.sh dotnet test --no-build --test-modules "$(subst $(space),;,$(strip $(OTHER_TEST_FILES)))"
	$(MAKE) testscripts

testscripts: ## Run the web app's unit tests and the script tests
	npm --prefix src/web test
	node --test "scripts/build/*.test.mjs"
	scripts/test-ai-setup.sh
	scripts/test-compose-credentials.sh
	scripts/test-deploy.sh
	scripts/test-host-test.sh
	scripts/build/test-build-metadata.sh
	scripts/build/test-release.sh
	scripts/dev/with-test-db.sh scripts/test-rate-limit.sh

budgets: ## Check the performance budgets, alone (after build)
	BREAKINGB_BUDGETS=1 scripts/dev/with-test-db.sh dotnet run --no-build --project tests/BreakingB.Web.Tests -- -class "*BudgetTests"
	BREAKINGB_BUDGETS=1 scripts/dev/with-test-db.sh dotnet run --no-build --project tests/BreakingB.Api.Tests -- -class "*UploadLimitTests"

licensed: ## Run the licensed tier before a release (after build): every file checked, a missing one fails
	scripts/dev/fetch-licensed.sh --check
	BREAKINGB_LICENSED=required dotnet run --no-build --project tests/BreakingB.Ingestion.Tests -- -class "*LicensedSourceTests"
	BREAKINGB_LICENSED=required scripts/dev/with-test-db.sh dotnet run --no-build --project tests/BreakingB.Accuracy.Tests -- -class "*LicensedTests"

lint: ## Check lint, formatting, generated docs and requirement IDs; change nothing
	dotnet format --verify-no-changes
	npm --prefix src/web run lint
	$(PRETTIER) --check --log-level warn .
	node scripts/build/accuracy.mjs --check
	node scripts/build/adr-index.mjs --check
	node scripts/build/api-reference.mjs --check
	node scripts/build/check-contract.mjs
	node scripts/build/check-observability.mjs
	node scripts/build/check-workflows.mjs
	node scripts/build/dataset-inventory.mjs --check
	node scripts/build/deploy-flags.mjs --check
	node scripts/build/glossary.mjs --check
	node scripts/build/input-shapes.mjs --check
	node scripts/build/settings-limits.mjs --check
	node scripts/build/reason-codes.mjs --check
	node scripts/build/rule-coverage.mjs --check
	node scripts/build/screenshots.mjs
	scripts/dev/with-test-db.sh node scripts/build/database-schema.mjs --check
	node scripts/build/trace-tests.mjs
	node scripts/build/web-contract.mjs --check

infra: ## Check the Helm chart, the Flux manifests and the Azure templates (needs helm, yq, az)
	scripts/build/check-chart.sh
	node scripts/build/check-flux.mjs
	scripts/build/check-bicep.sh

format: ## Fix lint and formatting
	dotnet format
	npm --prefix src/web run lint:fix
	$(PRETTIER) --write --log-level warn .

docs: ## Regenerate the generated docs (after build)
	node scripts/build/accuracy.mjs
	node scripts/build/adr-index.mjs
	BREAKINGB_WRITE_CONTRACTS=1 scripts/dev/with-test-db.sh dotnet run --no-build --project tests/BreakingB.Api.Tests -- -class "*ContractTests"
	node scripts/build/api-reference.mjs
	node scripts/build/dataset-inventory.mjs
	node scripts/build/deploy-flags.mjs
	node scripts/build/glossary.mjs
	node scripts/build/input-shapes.mjs
	node scripts/build/reason-codes.mjs
	node scripts/build/rule-coverage.mjs
	node scripts/build/settings-limits.mjs
	scripts/dev/with-test-db.sh node scripts/build/database-schema.mjs
	node scripts/build/web-contract.mjs

screenshots: ## Regenerate the documentation screenshots (after build)
	BREAKINGB_WRITE_SCREENSHOTS=1 scripts/dev/with-test-db.sh dotnet run --no-build --project tests/BreakingB.Web.Tests -- -class "*ScreenshotTests"
	node scripts/build/screenshots.mjs

licenses: ## Check dependency licenses (after setup and build)
	node scripts/build/check-licenses.mjs

check: build test budgets lint licenses infra ## Everything CI checks in code
