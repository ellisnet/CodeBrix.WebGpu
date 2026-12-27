#!/usr/bin/env bash
# run.sh [--update] - test the WGSL compiler with every patch of ../patches applied (Cargo.toml says what).
# Uses this machine's own cargo, like ../build-host.sh; installs and downloads nothing.
set -euo pipefail
trap 'rc=$?; echo "ERROR: naga-tests/run.sh failed (exit $rc) at line $LINENO: $BASH_COMMAND" >&2' ERR
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOLS_DIR="$(dirname "$HERE")"
SCRATCH="$TOOLS_DIR/build-scratch/naga-tests"
SRC="$SCRATCH/src"
rm -rf "$SRC"
mkdir -p "$SRC"
for d in naga wgpu-hal wgpu-native codebrix-wgpu naga-tests; do cp -a "$TOOLS_DIR/$d" "$SRC/$d"; done
ln -s "$TOOLS_DIR/vendor" "$SRC/vendor"
for p in "$TOOLS_DIR"/patches/*.patch; do
    ( cd "$SRC" && patch -p1 --forward --batch --quiet < "$p" ) || { echo "ERROR: $(basename "$p") did not apply." >&2; exit 1; }
done
if [ "${1:-}" = "--update" ]; then export NAGA_TESTS_UPDATE="$HERE/expected"; fi
cd "$SRC/naga-tests"
CARGO_TARGET_DIR="$SCRATCH/target" cargo test --locked
