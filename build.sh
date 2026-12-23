#!/usr/bin/env bash
# Builds the mod (FamilyTimeOnline.dll) and the hub (FamilyTimeServer.exe) into ./build
#
# Needs:
#   - .NET SDK (for the Roslyn compiler csc.dll)  -> builds the mod
#   - Mono (mcs)                                  -> builds the hub
#   - Your own copy of Family Time Ep. 4 (build 130). The mod is compiled against the
#     game's own libraries. They are NOT part of this repository.
#
# Usage:  GAME_DIR="/path/to/Family Time" ./build.sh
set -euo pipefail
cd "$(dirname "$0")"

GAME_DIR="${GAME_DIR:?Set GAME_DIR to your Family Time folder (the one with FamilyTime_Data)}"
M="$GAME_DIR/FamilyTime_Data/Managed"
CSC="${CSC:-$(ls -d "$(dirname "$(command -v dotnet)")"/../lib/dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | tail -1 || true)}"
[ -z "$CSC" ] && CSC="$(ls -d /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll /usr/share/dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | tail -1)"
[ -f "$CSC" ] || { echo "csc.dll not found, set CSC=/path/to/csc.dll"; exit 1; }

mkdir -p build
REFS=""
for r in mscorlib System System.Core UnityEngine.CoreModule UnityEngine.IMGUIModule \
         UnityEngine.TextRenderingModule UnityEngine.UIModule UnityEngine.UI Assembly-CSharp \
         Unity.Mathematics UnityEngine.AudioModule UnityEngine.ImageConversionModule; do
  REFS="$REFS -r:$M/$r.dll"
done

# The game ships stripped system libraries, so the mod uses -nostdlib against them.
dotnet "$CSC" -nologo -nostdlib -noconfig -target:library -optimize -unsafe -langversion:9 -deterministic \
  -out:build/FamilyTimeOnline.dll $REFS $(ls *.cs | grep -v "^Server.cs$")

mcs -nologo -optimize+ -out:build/FamilyTimeServer.exe Server.cs Protocol.cs

echo "Done: build/FamilyTimeOnline.dll, build/FamilyTimeServer.exe"
