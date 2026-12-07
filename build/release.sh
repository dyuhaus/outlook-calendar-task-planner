#!/usr/bin/env bash
# Builds a Task Planner release on Linux (SPEC section 15, CLAUDE.md "Releases").
#   build/release.sh 0.1.0
# Steps, each of which stops the release on failure:
#   1. clean working tree, version matches Directory.Build.props
#   2. restore in locked mode (lock files must match)
#   3. automated tests (TRX report)
#   4. NuGet vulnerability check (transitive packages included)
#   5. deterministic build of the exe, stamped with the git commit
#   6. tools/ReleaseCheck.cs: x64, .NET Framework 4.8, every dependency embedded
#   7. SHA-256 of the exe; download ZIP holding only the exe (owner's standard: never hand out a bare exe);
#      SPDX 2.2 SBOM with Microsoft sbom-tool
# Output: artifacts/vX.Y.Z/ (not committed). Copy the evidence files to docs/evidence/vX.Y.Z/ afterwards.
set -euo pipefail

VERSION="${1:?usage: build/release.sh X.Y.Z}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH" DOTNET_ROOT="$HOME/.dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

step() { printf '\n== %s\n' "$*"; }
fail() { printf 'RELEASE STOPPED: %s\n' "$*" >&2; exit 1; }

step "1. Preconditions"
PROPS_VERSION="$(grep -oP '(?<=<Version>)[^<]+' Directory.Build.props)"
[ "$PROPS_VERSION" = "$VERSION" ] || fail "Directory.Build.props has version $PROPS_VERSION, not $VERSION"
[ -z "$(git status --porcelain)" ] || fail "working tree is not clean"
COMMIT="$(git rev-parse HEAD)"
OUT="artifacts/v$VERSION"
EXE="TaskPlanner-v$VERSION.exe"
rm -rf "$OUT"
mkdir -p "$OUT/drop" "$OUT/sbom"
echo "version $VERSION, commit $COMMIT, SDK $(dotnet --version)"

step "2. Restore (locked mode)"
dotnet restore TaskPlanner.sln --locked-mode

step "3. Automated tests"
dotnet test tests/TaskPlanner.Core.Tests -c Release --no-restore \
  --logger "trx;LogFileName=tests.trx" --logger "console;verbosity=normal" \
  --results-directory "$OUT/test-results" | tee "$OUT/test-output.txt" \
  || fail "tests failed"
grep -q "^Test Run Successful." "$OUT/test-output.txt" || fail "test run not successful"

step "4. Vulnerability check"
dotnet list TaskPlanner.sln package --vulnerable --include-transitive | tee "$OUT/vulnerability-check.txt"
if grep -q "has the following vulnerable packages" "$OUT/vulnerability-check.txt"; then fail "vulnerable package found"; fi

step "5. Build"
dotnet build src/TaskPlanner.App -c Release --no-restore --no-incremental \
  -p:ContinuousIntegrationBuild=true -p:SourceRevisionId="$COMMIT" -o "$OUT/build"

step "6. Release check"
dotnet run tools/ReleaseCheck.cs -- "$OUT/build/TaskPlanner.exe" | tee "$OUT/release-check.txt"
grep -q "^OK$" "$OUT/release-check.txt" || fail "release check failed"

step "7. Hash and SBOM"
cp "$OUT/build/TaskPlanner.exe" "$OUT/drop/$EXE"
cp "$OUT/drop/$EXE" "$OUT/$EXE"
( cd "$OUT" && sha256sum "$EXE" > "$EXE.sha256" && cat "$EXE.sha256" )
ZIP="TaskPlanner-v$VERSION.zip"
dotnet run tools/ReleaseCheck.cs -- --zip "$OUT/$EXE" "$OUT/$ZIP" "$(git log -1 --format=%cI)"
( cd "$OUT" && sha256sum "$ZIP" > "$ZIP.sha256" && cat "$ZIP.sha256" )
DOTNET_ROLL_FORWARD=Major sbom-tool generate \
  -b "$OUT/drop" -bc "$ROOT/src/TaskPlanner.App" \
  -pn TaskPlanner -pv "$VERSION" -ps "Task Planner (internal tool)" \
  -nsb "https://github.com/dyuhaus/outlook-calendar-task-planner" \
  -m "$OUT/sbom" -V Warning
cp "$OUT/sbom/_manifest/spdx_2.2/manifest.spdx.json" "$OUT/TaskPlanner-v$VERSION.spdx.json"

{
  echo "Task Planner v$VERSION build record"
  echo "Built (UTC): $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "Commit: $COMMIT"
  echo "Built by: release.sh in the Anthropic-hosted Linux development workspace (no access to the tenant, mailbox or work PC)"
  echo ".NET SDK: $(dotnet --version) (Microsoft package from packages.microsoft.com, signature verified)"
  echo "sbom-tool: $(DOTNET_ROLL_FORWARD=Major sbom-tool --version 2>/dev/null | tail -1)"
  echo "Exe: $EXE, $(stat -c %s "$OUT/$EXE") bytes"
  echo "SHA-256: $(cut -d' ' -f1 "$OUT/$EXE.sha256")"
  echo "Download: $ZIP, $(stat -c %s "$OUT/$ZIP") bytes, SHA-256 $(cut -d' ' -f1 "$OUT/$ZIP.sha256") (holds only the exe)"
  echo
  echo "Shipped packages (resolved, from src/TaskPlanner.App/packages.lock.json):"
  dotnet run tools/ReleaseCheck.cs -- --packages src/TaskPlanner.App/packages.lock.json
} | tee "$OUT/build-info.txt"

step "8. Evidence and release notes"
EVIDENCE="docs/evidence/v$VERSION"
mkdir -p "$EVIDENCE"
cp "$(find "$OUT/test-results" -name tests.trx | head -1)" "$EVIDENCE/test-results.trx"
grep -E "^\s+(Passed|Failed|Skipped) |^Test Run |^Total tests:|^\s+(Passed|Failed|Skipped):" "$OUT/test-output.txt" | sed 's/ \[[^]]*\]$//' > "$EVIDENCE/test-summary.txt"
cp "$OUT/vulnerability-check.txt" "$OUT/release-check.txt" "$OUT/build-info.txt" "$OUT/$EXE.sha256" "$OUT/$ZIP.sha256" "$EVIDENCE/"
cp "$OUT/TaskPlanner-v$VERSION.spdx.json" "$EVIDENCE/"
SHA="$(cut -d' ' -f1 "$OUT/$EXE.sha256")"
SIZE="$(stat -c %s "$OUT/$EXE" | sed ':a;s/\B[0-9]\{3\}\>/,&/;ta')"
TOTAL="$(grep -oP "^Total tests: \K[0-9]+" "$OUT/test-output.txt" | tail -1)"
PASSED="$(grep -oP "^\s+Passed: \K[0-9]+" "$OUT/test-output.txt" | tail -1)"
TESTS="$PASSED of $TOTAL passed, 0 failed"
for f in "docs/releases/v$VERSION.md" "$EVIDENCE"/gate*-checklist.md; do
  [ -f "$f" ] && sed -i -e "s|__SHA256__|$SHA|g" -e "s|__COMMIT__|$COMMIT|g" -e "s|__SIZE__|$SIZE|g" -e "s|__TESTS__|$TESTS|g" "$f"
done
echo "Evidence written to $EVIDENCE; release notes and checklist filled in. Review and commit them."

step "Done"
ls -l "$OUT"
