#!/usr/bin/env bash
# Cloud environment setup script: paste into the cloud environment's "Setup script" field.
# Runs as root on Ubuntu 24.04 before each new session; keep it under ~5 minutes so it is cached.
set -euo pipefail

apt-get update
apt-get install -y ca-certificates curl

# .NET 10 SDK (Microsoft feed for Ubuntu 24.04)
curl -fsSLo /tmp/packages-microsoft-prod.deb https://packages.microsoft.com/config/ubuntu/24.04/packages-microsoft-prod.deb
dpkg -i /tmp/packages-microsoft-prod.deb
apt-get update
apt-get install -y dotnet-sdk-10.0

# Node 24 (the VM ships Node 22)
npm install -g n
n 24
hash -r

# Playwright browser for headless end-to-end tests (cached with the environment)
npx --yes playwright@1 install --with-deps chromium

# Pull the database image once so Compose and Testcontainers start fast
docker pull pgvector/pgvector:pg18 || true

dotnet --version
node --version
