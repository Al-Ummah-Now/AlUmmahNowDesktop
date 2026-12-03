#!/usr/bin/env bash
# Prints the next preview tag for the commit HEAD_SHA (default: origin/main), or nothing when that commit has
# nothing new since the last release tag. Used by .github/workflows/daily-preview.yml; run it locally to see what
# the next tag would be.
#   last vX.Y.Z-preview.N  ->  vX.Y.Z-preview.(N+1)
#   last vX.Y.Z            ->  vX.Y.(Z+1)-preview.1
#   no release tag         ->  v0.1.0-preview.1
set -euo pipefail

head="${1:-$(git rev-parse origin/main)}"
# versionsort.suffix: v1.2.3-preview.4 sorts before v1.2.3
last=$(git -c versionsort.suffix=- tag -l 'v*' --sort=-v:refname \
  | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+(-preview\.[0-9]+)?$' | head -n 1 || true)

if [ -z "$last" ]; then
  echo v0.1.0-preview.1
  exit 0
fi

if [ "$(git rev-list --count "$last..$head")" -eq 0 ]; then
  echo "nothing new on $head since $last" >&2
  exit 0
fi

if [[ "$last" =~ ^v([0-9]+)\.([0-9]+)\.([0-9]+)-preview\.([0-9]+)$ ]]; then
  echo "v${BASH_REMATCH[1]}.${BASH_REMATCH[2]}.${BASH_REMATCH[3]}-preview.$(( BASH_REMATCH[4] + 1 ))"
elif [[ "$last" =~ ^v([0-9]+)\.([0-9]+)\.([0-9]+)$ ]]; then
  echo "v${BASH_REMATCH[1]}.${BASH_REMATCH[2]}.$(( BASH_REMATCH[3] + 1 ))-preview.1"
fi
