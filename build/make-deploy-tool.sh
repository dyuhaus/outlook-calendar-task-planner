#!/usr/bin/env bash
# Builds the deployment tool (owner request of 2026-12-07): a ZIP the owner runs on his work PC to make an install
# package for other people's PCs from his installed, set-up Task Planner, with the app registration IDs filled in.
#   build/make-deploy-tool.sh 1.0
# The tool accepts only published releases from v1.0.2 on, by the exe hashes in docs/evidence/vX.Y.Z/. Rebuild it after
# each release so the new hash is known. Output: artifacts/deploy-tool/TaskPlanner-deployment-tool-vT.zip (+ .sha256).
# Deterministic: fixed file times, sorted entries.
set -euo pipefail
TOOL="${1:?usage: build/make-deploy-tool.sh TOOL_VERSION}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/build/deploy-tool"
OUT="$ROOT/artifacts/deploy-tool"
KIT="$OUT/TaskPlanner-deployment-tool-v$TOOL"
rm -rf "$KIT" && mkdir -p "$KIT/package-template"

ver_ge() { [ "$(printf '%s\n%s\n' "$2" "$1" | sort -V | head -1)" = "$2" ]; }
RELEASES=""; LIST=""
for f in $(ls "$ROOT"/docs/evidence/v*/TaskPlanner-v*.exe.sha256 | sort -V); do
  v="$(basename "$f" .exe.sha256)"; v="${v#TaskPlanner-v}"
  ver_ge "$v" 1.0.2 || continue
  h="$(cut -d' ' -f1 "$f")"
  [[ "$h" =~ ^[0-9a-f]{64}$ ]] || { echo "bad hash in $f" >&2; exit 1; }
  RELEASES+="    '$v' = '$h'"$'\n'
  LIST+="${LIST:+, }v$v"
done
[ -n "$RELEASES" ] || { echo "no releases found" >&2; exit 1; }

crlf() { sed 's/\r$//; s/$/\r/'; }
bom() { printf '\xef\xbb\xbf'; }  # Windows PowerShell 5.1 reads a BOM-less script as ANSI
python3 - "$SRC/Make-TaskPlannerDeployment.ps1.in" "$TOOL" "$RELEASES" > "$KIT/Make-TaskPlannerDeployment.ps1.tmp" <<'PY'
import sys
s = open(sys.argv[1]).read()
s = s.replace('@TOOL_VERSION@', sys.argv[2]).replace('@KNOWN_RELEASES@\n', sys.argv[3])
sys.stdout.write(s)
PY
{ bom; crlf < "$KIT/Make-TaskPlannerDeployment.ps1.tmp"; } > "$KIT/Make-TaskPlannerDeployment.ps1" && rm "$KIT/Make-TaskPlannerDeployment.ps1.tmp"
sed -e "s/@TOOL_VERSION@/$TOOL/g" -e "s/@KNOWN_LIST@/$LIST/g" "$SRC/README.txt.in" | crlf > "$KIT/README.txt"
crlf < "$SRC/Make-TaskPlannerDeployment.cmd" > "$KIT/Make-TaskPlannerDeployment.cmd"
crlf < "$SRC/DEPLOYMENT-TENANT-STEPS.txt" > "$KIT/DEPLOYMENT-TENANT-STEPS.txt"
for n in Install-TaskPlanner.ps1 Install-TaskPlanner.cmd Uninstall-TaskPlanner.ps1 Uninstall-TaskPlanner.cmd README.txt; do crlf < "$SRC/package-template/$n" > "$KIT/package-template/$n"; done
grep -q '@TOOL_VERSION@\|@KNOWN_RELEASES@\|@KNOWN_LIST@' -r "$KIT" && { echo "placeholders left" >&2; exit 1; }
# No real tenant data in the tool: the only GUIDs allowed are none at all.
grep -rEq '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}' "$KIT" && { echo "a GUID is in the tool" >&2; exit 1; }

STAMP="$(git -C "$ROOT" log -1 --format=%cd --date=format:%Y%m%d%H%M.%S)"
find "$KIT" -exec touch -t "$STAMP" {} +
ZIP="$OUT/TaskPlanner-deployment-tool-v$TOOL.zip"
rm -f "$ZIP"
( cd "$KIT" && find . -type f | sed 's|^\./||' | LC_ALL=C sort | zip -X -q "$ZIP" -@ )
( cd "$OUT" && sha256sum "$(basename "$ZIP")" > "$(basename "$ZIP").sha256" && cat "$(basename "$ZIP").sha256" )
unzip -l "$ZIP"
