#!/usr/bin/env bash
# Copies brands.json, the one brand file of the platform (wiki AUN-TENANTS 3.5), from AlUmmahNow's packages/tenancy and records
# the source commit and checksum. Then write Al Ummah Now's files again: node scripts/brands.mjs render default
# Usage: scripts/sync-brands.sh [ref]   (needs the gh CLI; ref defaults to main)
set -euo pipefail
ref=${1:-main}
path=packages/tenancy/brands.json
sha=$(gh api "repos/Al-Ummah-Now/AlUmmahNow/commits/$ref" --jq .sha)
gh api -H "Accept: application/vnd.github.raw" "repos/Al-Ummah-Now/AlUmmahNow/contents/$path?ref=$sha" > brands/brands.json
if command -v sha256sum >/dev/null; then sum=$(sha256sum brands/brands.json | cut -d' ' -f1); else sum=$(shasum -a 256 brands/brands.json | cut -d' ' -f1); fi
echo "Al-Ummah-Now/AlUmmahNow $sha $path sha256 $sum" > brands/SOURCE
node scripts/brands.mjs check
