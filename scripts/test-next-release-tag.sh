#!/usr/bin/env bash
# Checks scripts/next-release-tag.sh against a throwaway repository: the daily job must push full tags only.
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/next-release-tag.sh"
repo=$(mktemp -d); trap 'rm -rf "$repo"' EXIT
cd "$repo"
git init -q; git config user.name t; git config user.email t@example.com
commit() { git commit -q --allow-empty -m "$1"; }
expect() { local got; got=$(bash "$script" HEAD 2>/dev/null); [ "$got" = "$1" ] || { echo "FAIL ($2): expected '$1', got '$got'"; exit 1; }; echo "ok: $2 -> '${1:-nothing}'"; }

commit one;                                  expect v0.1.0       "no release tag"
git tag v0.1.0;                              expect ""           "nothing new since v0.1.0"
commit two;                                  expect v0.1.1       "after a full release, the patch bumped"
git tag v0.1.1-preview.1; commit three;      expect v0.1.1       "after a hand-pushed preview, the version it tested"
git tag v0.1.1; git tag v0.1.2-preview.1     # a preview of the next one, on the same commit
                                             expect ""           "nothing new since the preview"
commit four;                                 expect v0.1.2       "preview v0.1.2-preview.1 -> v0.1.2"
git tag v0.1.2; git tag v0.1.10 HEAD; commit five
                                             expect v0.1.11      "versions sort as numbers, not text"
