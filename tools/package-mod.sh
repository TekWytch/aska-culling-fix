#!/usr/bin/env bash
# Build the release zip from a compiled DLL.
#
#   tools/package-mod.sh out/AskaCullingFix.dll
#   tools/package-mod.sh out/AskaCullingFix.dll --out aska-culling-fix-v0.1.26.zip
#
# The zip lays the DLL out the way Nexus Mods / manual installs expect:
#
#   BepInEx/plugins/AskaCullingFix.dll
#   README.md
#   LICENSE
#
# Version comes from CullingFixPlugin.Version in src/CullingFix.cs, so the
# filename can never disagree with the assembly. Nothing game-derived is added:
# the plugin ships one DLL, built from this repository's source.
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CSPROJ="$HERE/src/CullingFix.csproj"
SOURCES="$HERE/src/CullingFix.cs"

DLL="${1:-$HERE/out/AskaCullingFix.dll}"
OUT=""
[[ "${2:-}" == "--out" ]] && OUT="${3:-}"

[[ -f "$DLL" ]] || { echo "no DLL at $DLL — build first (see README: Building from source)" >&2; exit 1; }

VERSION="$(sed -nE 's/.*<Version>([^<]+)<\/Version>.*/\1/p' "$CSPROJ" | head -1)"
[[ -n "$VERSION" ]] || { echo "could not read <Version> from $CSPROJ" >&2; exit 1; }

# The assembly and the csproj must agree, or the zip name lies about what it holds.
CONST_VERSION="$(sed -nE 's/.*public const string Version = "([^"]+)".*/\1/p' "$SOURCES" | head -1)"
if [[ -n "$CONST_VERSION" && "$CONST_VERSION" != "$VERSION" ]]; then
  echo "version mismatch: csproj says $VERSION, CullingFix.cs says $CONST_VERSION" >&2
  exit 1
fi

# The staging step cd's into a temp dir, so a relative --out would be created there and
# deleted with the trap. Resolve it against the caller's directory first.
OUT="${OUT:-$HERE/aska-culling-fix-v$VERSION.zip}"
[[ "$OUT" = /* ]] || OUT="$PWD/$OUT"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

mkdir -p "$STAGE/BepInEx/plugins"
cp "$DLL" "$STAGE/BepInEx/plugins/AskaCullingFix.dll"
cp "$HERE/README.md" "$HERE/LICENSE" "$STAGE/"
# Fixed timestamps keep the zip reproducible for a given DLL + README.
find "$STAGE" -exec touch -t 202601010000 {} +

rm -f "$OUT"
( cd "$STAGE" && zip -qrX "$OUT" . )

echo "$OUT"
ls -l "$OUT" | awk '{print $5" bytes"}'
command -v sha256sum >/dev/null && sha256sum "$OUT"
