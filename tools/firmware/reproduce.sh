#!/bin/bash
# Rebuilds Dolphin Boot's base DOL from firmware/ and compares its SHA-256 with
# assets/firmware/dolphin-boot/contract.json.
#
#   tools/firmware/reproduce.sh <empty work folder>
#
# Run it from the repository root in an MSYS2 shell with devkitPPC, GNU Make, Go and Python 3
# with pyelftools (see README.md). It writes only under the work folder.
set -euo pipefail

work="${1:?empty work folder}"
root="$(pwd)"
manifest="$root/assets/firmware/dolphin-boot/contract.json"
[ -f "$manifest" ] || { echo "Run it from the repository root: $manifest is missing" >&2; exit 2; }
[ -d "$root/firmware/cubeboot" ] || { echo "firmware/ is missing" >&2; exit 2; }
mkdir -p "$work"
[ -z "$(ls -A "$work")" ] || { echo "The work folder must be empty: $work" >&2; exit 2; }

cp -r "$root/firmware/." "$work"

export DEVKITPRO="${DEVKITPRO:-/opt/devkitpro}"
export DEVKITPPC="${DEVKITPPC:-$DEVKITPRO/devkitPPC}"
export GOROOT="${GOROOT:-/mingw64/lib/go}"
export GOCACHE="$work/.gocache"
export CUBIBOOT_VERSION=new-ui-dolphin
# make links the objects in the order the locale sorts their names: fix it, or the hash changes.
export LC_ALL=en_US.UTF-8
export PATH="$DEVKITPRO/tools/bin:$DEVKITPPC/bin:/mingw64/bin:$PATH"

# The menu build compiles the file system sources of cubeboot/.
rm -rf "$work/patches/source/emu"
cp -r "$work/cubeboot/source/emu" "$work/patches/source/emu"
(cd "$work/cubeboot" && make clean > "$work/build-clean.log" 2>&1 && make > "$work/build.log" 2>&1) \
    || { echo "Build failed: $work/build.log" >&2; exit 1; }

built="$(sha256sum "$work/cubeboot/cubeboot.dol" | cut -d' ' -f1 | tr '[:lower:]' '[:upper:]')"
expected="$(grep -o '"sha256": *"[0-9A-Fa-f]*"' "$manifest" | head -1 | grep -o '[0-9A-Fa-f]\{64\}' | tr '[:lower:]' '[:upper:]')"
echo "built    $built"
echo "expected $expected"
[ "$built" = "$expected" ] && echo "identical" || { echo "DIFFERENT" >&2; exit 1; }
