#!/usr/bin/env bash
# Builds the work-PC test kit after build/release.sh (owner's standard of 2026-12-07: no manual test steps).
#   build/make-test-kit.sh 0.3.3
# Output: artifacts/vX.Y.Z/TaskPlanner-vX.Y.Z-test-kit.zip holding the exe, the PowerShell test run with the release
# hash built in, its .cmd launcher and a README. Deterministic: fixed file times, sorted entries.
set -euo pipefail
VERSION="${1:?usage: build/make-test-kit.sh X.Y.Z}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/artifacts/v$VERSION"
EXE="TaskPlanner-v$VERSION.exe"
[ -f "$OUT/$EXE" ] && [ -f "$OUT/$EXE.sha256" ] || { echo "run build/release.sh $VERSION first" >&2; exit 1; }
SHA="$(cut -d' ' -f1 "$OUT/$EXE.sha256")"
KIT="$OUT/kit"
rm -rf "$KIT" && mkdir -p "$KIT"
sed -e "s/@VERSION@/$VERSION/g" -e "s/@SHA256@/$SHA/g" "$ROOT/build/test-kit/Run-TaskPlannerTests.ps1.in" | sed 's/$/\r/' > "$KIT/Run-TaskPlannerTests.ps1"
sed -e "s/@VERSION@/$VERSION/g" -e "s/@SHA256@/$SHA/g" "$ROOT/build/test-kit/README.txt.in" | sed 's/$/\r/' > "$KIT/README.txt"
sed "s/\r$//; s/$/\r/" "$ROOT/build/test-kit/Run-TaskPlannerTests.cmd" > "$KIT/Run-TaskPlannerTests.cmd"
cp "$OUT/$EXE" "$OUT/$EXE.sha256" "$KIT/"
grep -q '@VERSION@\|@SHA256@' "$KIT/Run-TaskPlannerTests.ps1" && { echo "placeholders left" >&2; exit 1; }
STAMP="$(git -C "$ROOT" log -1 --format=%cd --date=format:%Y%m%d%H%M.%S)"
find "$KIT" -type f -exec touch -t "$STAMP" {} +
ZIP="$OUT/TaskPlanner-v$VERSION-test-kit.zip"
rm -f "$ZIP"
( cd "$KIT" && ls | LC_ALL=C sort | zip -X -q "$ZIP" -@ )
( cd "$OUT" && sha256sum "$(basename "$ZIP")" > "$(basename "$ZIP").sha256" && cat "$(basename "$ZIP").sha256" )
unzip -l "$ZIP"
