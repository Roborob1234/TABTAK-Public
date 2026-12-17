#!/usr/bin/env bash
# Pre-release gate for TABTAK. Run before every release; ship only when it ends with "GATE PASSED".
#   tools/release-check.sh <version> <out-dir>
# 1. Builds the EXE, the unit tests and the feature checks.
# 2. Checks the version is the same in the project, the manifest and the README.
# 3. Runs the unit tests (CoT/NMEA parsing, MGRS, rasters, track store, UDP, data packages).
# 4. Runs tests/ReleaseCheck against the real app window under Mono + Xvfb: UDP feeds, every top-bar
#    icon, every menu tile and panel button, edit top bar, contacts/details, online tiles from a
#    customMapSource XML, offline imagery, MBTiles, elevation, data packages, settings, Field Tablet
#    registration, chat, markers sent to ArmaTAK (checked with ArmaTAK's own Rust parsers), Field Tablet
#    registration, label overlap, layout at several sizes, and the tablet hosting rule (all UI drawn
#    by the one map control, captured through WM_PRINT the way a window-capturing host sees it).
# 5. Writes <out-dir>/release-check-<version>.md with every result and what the gate cannot check.
# Needs: dotnet-sdk-8.0, mono (+ libmono-system-windows-forms4.0-cil, libmono-system-io-compression4.0-cil), xvfb.
# On Windows run it from Git Bash (or tools/release-check.ps1): the .NET 8 SDK and Python are enough. The feature
# checks then run natively on .NET Framework 4.8 in a real window, with %LOCALAPPDATA% pointed at a scratch folder
# (TABTAK_LOCALAPPDATA) so the run never touches your settings, markers or Rabbit Field Tablet entries.
set -uo pipefail
VER="$1"; OUT="$(mkdir -p "$2" && cd "$2" && pwd)"; HERE="$(cd "$(dirname "$0")/.." && pwd)"
REPORT="$OUT/release-check-$VER.md"; FAILS=0
log() { echo "$*" | tee -a "$OUT/gate.log"; }
WIN=0; case "$(uname -s)" in MINGW*|MSYS*|CYGWIN*) WIN=1 ;; esac
PY=python3; [ $WIN -eq 1 ] && command -v python >/dev/null && PY=python   # python3 on Windows is often the Store stub
: > "$OUT/gate.log"

log "== Build"
for p in src tests tests/ReleaseCheck; do
  if dotnet build "$HERE/$p" -c Release -nologo -v q >"$OUT/build-$(basename $p).log" 2>&1; then log "PASS  build $p"; else log "FAIL  build $p"; FAILS=$((FAILS+1)); fi
done

log "== Version $VER"
V4="$VER.0"; [[ "$VER" =~ ^[0-9]+\.[0-9]+$ ]] && V4="$VER.0.0"
grep -q "<Version>$VER.0</Version>\|<Version>$VER</Version>" "$HERE/src/ArmaTakMap.csproj" && log "PASS  csproj version" || { log "FAIL  csproj version is not $VER"; FAILS=$((FAILS+1)); }
grep -q "assemblyIdentity version=\"$V4\"" "$HERE/src/app.manifest" && log "PASS  app.manifest version" || { log "FAIL  app.manifest version is not $V4"; FAILS=$((FAILS+1)); }
head -1 "$HERE/README.md" | grep -q "v$VER" && log "PASS  README title version" || { log "FAIL  README title is not v$VER"; FAILS=$((FAILS+1)); }
grep -q "\"version\": *\"$VER\"" "$HERE/latest.json" && log "PASS  latest.json version (update checker)" || { log "FAIL  latest.json version is not $VER (the update checker reads it)"; FAILS=$((FAILS+1)); }

log "== Unit tests"
UT="$(cd "$HERE/tests" && dotnet run -c Release --no-build 2>&1)"; echo "$UT" > "$OUT/unit-tests.log"
UT="$(echo "$UT" | tr -d '\r')"
UPASS=$(echo "$UT" | sed -n 's/^\([0-9]*\) passed, \([0-9]*\) failed$/\1/p' | tail -1); UFAIL=$(echo "$UT" | sed -n 's/^\([0-9]*\) passed, \([0-9]*\) failed$/\2/p' | tail -1)
UPASS=${UPASS:-0}; UFAIL=${UFAIL:-1}
log "unit tests: $UPASS passed, $UFAIL failed"; FAILS=$((FAILS+UFAIL))
[ "$UPASS" -gt 0 ] || { log "FAIL  unit tests did not run"; FAILS=$((FAILS+1)); }

[ -f "$HERE/tests/data/plain.mbtiles" ] || $PY -I "$HERE/tests/make_mbtiles.py" >/dev/null
WORK="$(mktemp -d)"; cp "$HERE"/tests/ReleaseCheck/bin/Release/net48/*.exe "$WORK/"; : > "$WORK/settings.ini"
export HOME="$WORK/home"; mkdir -p "$HOME"
if [ $WIN -eq 1 ]; then
  log "== Feature checks (real window, Windows .NET Framework)"
  mkdir -p "$WORK/localappdata"; export TABTAK_LOCALAPPDATA="$(cygpath -w "$WORK/localappdata")"
  (cd "$WORK" && timeout 600 ./ReleaseCheck.exe "$(cygpath -w "$OUT/feature-check")" "$(cygpath -w "$HERE")" "$VER" > "$OUT/feature-check.log" 2>&1); RC=$?
  unset TABTAK_LOCALAPPDATA
else
  log "== Feature checks (real window, Mono + Xvfb)"
  DISP=:$((90 + RANDOM % 9)); Xvfb $DISP -screen 0 1700x1000x24 >/dev/null 2>&1 & XV=$!; sleep 1
  (cd "$WORK" && DISPLAY=$DISP timeout 600 mono ReleaseCheck.exe "$OUT/feature-check" "$HERE" "$VER" > "$OUT/feature-check.log" 2>&1); RC=$?
  kill $XV 2>/dev/null
fi
rm -rf "$WORK"
FPASS=$(grep -c '^PASS' "$OUT/feature-check/results.txt" 2>/dev/null || true); FFAIL=$(grep -c '^FAIL' "$OUT/feature-check/results.txt" 2>/dev/null || true)
FPASS=${FPASS:-0}; FFAIL=${FFAIL:-0}; [ "$FPASS" -gt 0 ] || { log "FAIL  feature checks did not run"; FAILS=$((FAILS+1)); }
[ "$RC" -ne 0 ] && [ "$FFAIL" -eq 0 ] && { FFAIL=1; log "FAIL  feature checks exited with $RC (see feature-check.log)"; }
FSKIP=$(grep -c "^SKIP" "$OUT/feature-check/results.txt" 2>/dev/null || true); FSKIP=${FSKIP:-0}
log "feature checks: $FPASS passed, $FFAIL failed$([ "$FSKIP" -gt 0 ] && echo ", $FSKIP skipped (public build: tester add-on content not in it)")"; FAILS=$((FAILS+FFAIL))

log "== ArmaTAK accepts what the map sends (ArmaTAK's own Rust parsers)"
ARMATAK_REPO="${ARMATAK_REPO:-$HERE/../armatak-private}"
if [ -f "$ARMATAK_REPO/src/geochat.rs" ] && command -v rustc >/dev/null && [ -d "$OUT/feature-check/sent" ]; then
  $PY -I "$HERE/tools/armatak_conformance.py" "$ARMATAK_REPO" "$OUT/feature-check/sent" "$OUT/armatak-conformance" > "$OUT/armatak-conformance.log" 2>&1
  CPASS=$(grep -c '^PASS' "$OUT/armatak-conformance.log" || true); CFAIL=$(grep -c '^FAIL' "$OUT/armatak-conformance.log" || true)
  CPASS=${CPASS:-0}; CFAIL=${CFAIL:-0}; [ "$CPASS" -gt 0 ] || CFAIL=$((CFAIL+1))
  log "ArmaTAK parser checks: $CPASS passed, $CFAIL failed"; FAILS=$((FAILS+CFAIL))
else
  log "SKIP  ArmaTAK parser checks (set ARMATAK_REPO to the ArmaTAK source and install rustc)"
fi

{
  echo "# TABTAK v$VER release check"
  echo
  echo "Run $(date -u '+%Y-%m-%d %H:%M UTC'). Result: **$([ $FAILS -eq 0 ] && echo "PASSED" || echo "FAILED ($FAILS)")**"
  echo
  echo "## Build, version and unit tests"
  echo '```'; grep -E '^(PASS|FAIL)|unit tests' "$OUT/gate.log"; echo '```'
  echo
  echo "## Feature checks in the running app"
  echo "Every check below drives the real window: packets go over UDP, taps go through the map's own mouse handling, and pages are captured through WM_PRINT. Screenshots of each page are in feature-check/."
  echo '```'; cat "$OUT/feature-check/results.txt" 2>/dev/null; echo '```'
  echo
  if [ -f "$OUT/armatak-conformance.log" ]; then
    echo "## ArmaTAK accepts what the map sends"
    echo "Every chat message and marker the feature checks sent was fed to ArmaTAK's own parsers (parse_geochat and parse_tak_marker, copied unchanged from its source and compiled)."
    echo '```'; cat "$OUT/armatak-conformance.log"; echo '```'
    echo
  fi
  echo "## Not covered by this gate (check by hand in the tablet)"
  echo "- Running inside Rabbit Field Tablet itself, and inside Arma. The gate enforces the rule that fixed the blank panel (one custom-drawn control, nothing in child windows) but cannot run the tablet's host."
  [ $WIN -eq 1 ] && echo "- Mono under Linux (this run was on Windows .NET Framework 4.8). Display scaling other than this PC's." || echo "- Windows-native rendering, fonts and display scaling. The checks run on Mono under Linux."
  echo "- Live tiles from tiles.clearedhot.ca (blocked from the build machine). A local tile server stands in."
  echo "- Windows file pickers (they are modal). The same load functions are called directly."
  echo "- The tablet pointer in game: the gate checks TABTAK draws its pointer when input arrives without the Windows cursor or with Arma in front, not that the tablet delivers input that way."
  echo "- Typing into fields while Arma keeps keyboard focus (the tablet's keyboard handling)."
  echo "- ArmaTAK's own sending: packets are generated in the ArmaTAK format by the gate."
  echo "- The Arma side after ArmaTAK parses a marker or chat (the SQF that draws the Arma marker or delivers the chat)."
  echo "- Large real MBTiles files (the test files are small but use the same layouts, 1 KiB pages and multi-level b-trees)."
  echo "- The rename move on a real Windows profile (checked with the same code in a test profile; Windows paths, and a tile cache held open by the old app, are not tried)."
  echo "- ArmaTAK's player chat relay between players in a real multiplayer game (its SQF passes hemtt check; the messages it sends were checked here in ArmaTAK's exact format)."
  echo "- That Rabbit Field Tablet launches the entry: the checks compare it byte for byte with the entry the tablet's own Add Windows app wrote on Rob's PC (custom_ and 24 hex digits, one per EXE, other apps untouched, nothing changed at start), not the tablet itself."
  echo "- Heights against Arma in game: ft MSL is HAE minus the EGM96 geoid (1° table from the model ArmaTAK uses, within about a metre in most places), checked against that model here, not against Arma."
  echo "- Whether TABTAK's 2525 symbols match ATAK's own drawing of every type (they come from milsymbol, an independent implementation of the same standard; the frames, colours and the symbols for every type ArmaTAK sends are checked)."
  echo "- A real TAK Server: the unit tests run TABTAK's TAK Server link against a stand-in (HTTPS enrollment that signs the CSR with its own CA, and a TLS streaming port that wants a client certificate from it), not TAK Server itself, and not group (IN/OUT) behaviour. The certificate store is checked on .NET 8 under Linux, not Windows."
  echo "- ArmaTAK handing out the account for a side or Zeus slot in a real multiplayer game (its SQF passes hemtt check; the gate sends the account CoT in ArmaTAK's format)."
} > "$REPORT"
log "report: $REPORT"
[ $FAILS -eq 0 ] && log "GATE PASSED" || log "GATE FAILED ($FAILS)"
exit $FAILS
