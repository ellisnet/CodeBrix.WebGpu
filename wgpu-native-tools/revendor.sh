#!/usr/bin/env bash
# ==============================================================================================
# revendor.sh - (re)make or verify vendor/, the source of every Rust crate the build compiles
# ==============================================================================================
#
#   ./revendor.sh             write vendor/ anew from codebrix-wgpu/Cargo.lock (crates.io: network)
#   ./revendor.sh --offline   the same, taking the crates from this user's cargo cache only
#   ./revendor.sh --check     change nothing, use no network: exit 1 unless vendor/ holds exactly
#                             the crates of codebrix-wgpu/Cargo.lock, each with the lock's checksum
#                             and every file as its .cargo-checksum.json records it
#
# THE RULE (README.txt): nothing that ends up in a package is fetched when it is built. vendor/ is
# `cargo vendor --locked --versioned-dirs`: one NAME-VERSION folder per crates.io package of the
# lock, for every platform, UNMODIFIED (only .gitignore / .gitattributes files are left out). codebrix-wgpu/.cargo/config.toml makes cargo read it in
# place of crates.io and turns cargo's network off. wgpu-hal and naga are not in it: the build
# patches them, so their source is wgpu-hal/ and naga/ beside vendor/ (patches/README.txt). Never edit a file under vendor/.
#
# Run it only for a recorded upstream bump (refresh-upstream.sh runs it), never as part of a build.
# Needs: bash, jq, sha256sum, awk; to write also cargo and patch. Installs nothing.
# ==============================================================================================
set -euo pipefail
trap 'rc=$?; echo "ERROR: revendor.sh failed (exit $rc) at line $LINENO: $BASH_COMMAND" >&2' ERR

TOOLS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
VENDOR="$TOOLS_DIR/vendor"
LOCK="$TOOLS_DIR/codebrix-wgpu/Cargo.lock"
MODE=write; OFFLINE=()
case "${1:-}" in
    --check)   MODE=check ;;
    --offline) OFFLINE=(--offline) ;;
    "")        ;;
    *) echo "usage: $0 [--offline | --check]" >&2; exit 2 ;;
esac
for t in jq sha256sum awk; do
    command -v "$t" > /dev/null 2>&1 || { echo "ERROR: $t is not installed (this script installs nothing)." >&2; exit 1; }
done

# "name-version checksum" of every crates.io package of the lock (a path package has no source).
lock_crates() {
    awk '
        function flush() { if (s) print n "-" v " " c }
        /^\[\[package\]\]/ { flush(); n = v = c = ""; s = 0 }
        /^name = / { n = $3; gsub(/"/, "", n) } /^version = / { v = $3; gsub(/"/, "", v) }
        /^source = "registry/ { s = 1 } /^checksum = / { c = $3; gsub(/"/, "", c) }
        END { flush() }' "$LOCK" | LC_ALL=C sort
}

# $1 = a vendor folder: complete, nothing extra, every byte as recorded.
check() {
    local vendor="$1" bad=0 crate have listed
    have="$(for crate in "$vendor"/*/; do
                printf '%s %s\n' "$(basename "$crate")" "$(jq -r .package "$crate/.cargo-checksum.json")"
            done | LC_ALL=C sort)"
    if [ "$have" != "$(lock_crates)" ]; then
        echo "ERROR: vendor/ is not the crate set of codebrix-wgpu/Cargo.lock (< lock, > vendor):" >&2
        diff <(lock_crates) <(printf '%s\n' "$have") >&2 || true
        bad=1
    fi
    for crate in "$vendor"/*/; do
        listed="$(jq -r '.files | keys[]' "$crate/.cargo-checksum.json" | LC_ALL=C sort)"
        if [ "$listed" != "$(cd "$crate" && find . -type f ! -path ./.cargo-checksum.json | sed 's|^\./||' | LC_ALL=C sort)" ]; then
            echo "ERROR: $(basename "$crate"): files missing or added" >&2; bad=1
        fi
        ( cd "$crate" && jq -r '.files | to_entries[] | "\(.value)  \(.key)"' .cargo-checksum.json | sha256sum -c --quiet ) \
            || { echo "ERROR: $(basename "$crate"): a file differs from its recorded checksum" >&2; bad=1; }
    done
    [ "$bad" -eq 0 ] || return 1
    echo "vendor/ is exactly codebrix-wgpu/Cargo.lock: $(lock_crates | wc -l) crates, $(find "$vendor" -type f | wc -l) files, every checksum right"
}

if [ "$MODE" = check ]; then
    [ -d "$VENDOR" ] || { echo "ERROR: $VENDOR is missing. It is part of this repository - restore it from git." >&2; exit 1; }
    check "$VENDOR"
    exit 0
fi

for t in cargo patch; do
    command -v "$t" > /dev/null 2>&1 || { echo "ERROR: $t is not installed (this script installs nothing)." >&2; exit 1; }
done
WORK="$TOOLS_DIR/build-scratch/revendor"
rm -rf "$TOOLS_DIR/build-scratch/revendor"; mkdir -p "$WORK/src"
cp -a "$TOOLS_DIR/wgpu-native" "$TOOLS_DIR/wgpu-hal" "$TOOLS_DIR/naga" "$TOOLS_DIR/codebrix-wgpu" "$WORK/src/"
rm -rf "$TOOLS_DIR/build-scratch/revendor/src/codebrix-wgpu/.cargo"      # it would make cargo read vendor/ itself
for p in "$TOOLS_DIR"/patches/*.patch; do
    ( cd "$WORK/src" && patch -p1 --forward --batch --quiet < "$p" ) || { echo "ERROR: $(basename "$p") did not apply." >&2; exit 1; }
done
( cd "$WORK/src/codebrix-wgpu" && cargo vendor "${OFFLINE[@]}" --locked --versioned-dirs "$WORK/vendor" > /dev/null )
# The same bytes on every run: git's own files are left out everywhere (cargo leaves them out except in some
# subfolders), and the keys of each checksum file are sorted.
find "$WORK/vendor" -type f \( -name .gitignore -o -name .gitattributes \) -delete
for crate in "$WORK/vendor"/*/; do
    jq -cSj '.files |= with_entries(select(.key | test("(^|/)[.]git(ignore|attributes)$") | not))' "$crate/.cargo-checksum.json" > "$WORK/sums"
    cp "$WORK/sums" "$crate/.cargo-checksum.json"
done
check "$WORK/vendor"
if [ -d "$VENDOR" ]; then
    echo "changed crates (< old, > new):"; diff <(ls "$VENDOR") <(ls "$WORK/vendor") | grep '^[<>]' || echo "  none"
fi
rm -rf "$TOOLS_DIR/vendor"
mv "$WORK/vendor" "$VENDOR"
rm -rf "$TOOLS_DIR/build-scratch/revendor"
echo "written: vendor/"
