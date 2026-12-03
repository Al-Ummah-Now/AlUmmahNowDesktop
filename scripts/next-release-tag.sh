#!/usr/bin/env bash
# Prints the next full release tag for the commit HEAD_SHA (default: origin/main), or nothing when that commit has
# nothing new since the last release tag. Used by .github/workflows/daily-release.yml; run it locally to see what
# the next tag would be. Routine releases are full releases (docs/RELEASE.md); -preview.N tags are only pushed by
# hand, for a build someone wants tested first.
#   last vX.Y.Z            ->  vX.Y.(Z+1)
#   last vX.Y.Z-preview.N  ->  vX.Y.Z      (the version that preview was testing)
#   no release tag         ->  v0.1.0
set -euo pipefail

head="${1:-$(git rev-parse origin/main)}"
# versionsort.suffix: v1.2.3-preview.4 sorts before v1.2.3
last=$(git -c versionsort.suffix=- tag -l 'v*' --sort=-v:refname \
  | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+(-preview\.[0-9]+)?$' | head -n 1 || true)

if [ -z "$last" ]; then
  echo v0.1.0
  exit 0
fi

if [ "$(git rev-list --count "$last..$head")" -eq 0 ]; then
  echo "nothing new on $head since $last" >&2
  exit 0
fi

if [[ "$last" =~ ^v([0-9]+)\.([0-9]+)\.([0-9]+)-preview\.([0-9]+)$ ]]; then
  echo "v${BASH_REMATCH[1]}.${BASH_REMATCH[2]}.${BASH_REMATCH[3]}"
elif [[ "$last" =~ ^v([0-9]+)\.([0-9]+)\.([0-9]+)$ ]]; then
  echo "v${BASH_REMATCH[1]}.${BASH_REMATCH[2]}.$(( BASH_REMATCH[3] + 1 ))"
fi
