#!/usr/bin/env bash
# Dev container postStartCommand: reminders printed on every start.
cat <<'EOF'

Breaking B dev container
  - The app and its database run in Docker Compose on the host: run
    `docker compose up` in a terminal on your machine, not in here.
  - Do not run `az login` during autonomous build runs.

EOF
