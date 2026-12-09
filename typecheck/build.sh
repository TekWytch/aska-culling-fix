#!/usr/bin/env bash
# Type-check CullingFix.cs against ASKA's shipped assemblies.
#
# No BepInEx install required: ASKA's Cpp2IL DummyDll set supplies the game types
# (WorldManager, SandSailorStudio.Culling.*), and typecheck/Shim.cs supplies the
# BepInEx + Harmony surface. Proves every game API call exists with the signature
# we assume — it does NOT prove runtime behaviour.
#
# Requirements: dotnet SDK 8+, and ASKA's DummyDll (Cpp2IL output).

set -euo pipefail

DLL_DIR="${ASKA_DLL_DIR:-}"
if [ -z "$DLL_DIR" ]; then
  echo "set ASKA_DLL_DIR to the folder holding Il2CppDummyDll/Assembly-CSharp.dll" >&2
  exit 1
fi

[[ -f "$DLL_DIR/Assembly-CSharp.dll" ]]      || { echo "missing $DLL_DIR/Assembly-CSharp.dll"; exit 1; }
[[ -f "$DLL_DIR/SandSailorStudio.dll" ]]     || { echo "missing $DLL_DIR/SandSailorStudio.dll"; exit 1; }

# Reference the runtime's implementation assemblies rather than the net8.0
# ref-pack: the DummyDll set is compiled against System.Private.CoreLib, and
# implicit framework refs collide with it (CS0433). Hence CoreDir + the
# DisableImplicitFrameworkReferences flag already set in Typecheck.csproj.
CORE_DIR="$(dirname "$(find "${DOTNET_ROOT:-$HOME/.dotnet}" -path '*/shared/Microsoft.NETCore.App/8.*/System.Private.CoreLib.dll' | sort | tail -1)")"
[[ -n "$CORE_DIR" && -d "$CORE_DIR" ]] || { echo "no Microsoft.NETCore.App 8.x runtime found"; exit 1; }

cd "$(dirname "$0")"
rm -rf obj bin

dotnet build -v q --nologo \
  -p:AskaDll="$DLL_DIR" \
  -p:CoreDir="$CORE_DIR"

echo "typecheck OK — CullingFix.cs compiles against $DLL_DIR"
