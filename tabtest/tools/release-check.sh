#!/usr/bin/env bash
# Pre-release gate for TABTEST. Ship only when it ends with "GATE PASSED".
#   tools/release-check.sh <version> <out-dir>
# Env: TABTAK_SRC = TABTAK's src folder (its parser/track store are compiled into the checks, unchanged)
#      TABTAK_EXE = TABTAK.exe (optional: plays the patrol into the real TABTAK window for the guide picture)
# Needs: dotnet-sdk-8.0, mono, xvfb, xdotool, imagemagick.
set -uo pipefail
VER="$1"; OUT="$(mkdir -p "$2" && cd "$2" && pwd)"; HERE="$(cd "$(dirname "$0")/.." && pwd)"
TABTAK_SRC="${TABTAK_SRC:-$HERE/../src}"; TABTAK_SRC="$(cd "$TABTAK_SRC" && pwd)"
REPORT="$OUT/release-check-$VER.md"; FAILS=0
log() { echo "$*" | tee -a "$OUT/gate.log"; }
: > "$OUT/gate.log"

log "== Build"
for p in src tests tests/UiCheck; do
  if dotnet build "$HERE/$p" -c Release -nologo -v q -p:TabTakSrc="$TABTAK_SRC" >"$OUT/build-$(basename $p).log" 2>&1; then log "PASS  build $p"; else log "FAIL  build $p"; FAILS=$((FAILS+1)); fi
done

log "== Version $VER"
V3="$VER"; [[ "$VER" =~ ^[0-9]+\.[0-9]+$ ]] && V3="$VER.0"
grep -q "<Version>$V3</Version>" "$HERE/src/TabTest.csproj" && log "PASS  csproj version" || { log "FAIL  csproj version is not $VER"; FAILS=$((FAILS+1)); }
grep -q "assemblyIdentity version=\"$V3.0\"" "$HERE/src/app.manifest" && log "PASS  app.manifest version" || { log "FAIL  app.manifest version"; FAILS=$((FAILS+1)); }
head -1 "$HERE/README.md" | grep -q "v$VER" && log "PASS  README title version" || { log "FAIL  README title is not v$VER"; FAILS=$((FAILS+1)); }
grep -q 'level="asInvoker"' "$HERE/src/app.manifest" && log "PASS  runs at normal user level (asInvoker)" || { log "FAIL  manifest is not asInvoker"; FAILS=$((FAILS+1)); }

log "== Scenario and protocol checks (TABTAK's own parser and track store)"
(cd "$HERE/tests" && dotnet run -c Release --no-build -- "$OUT/unit-results.txt" > "$OUT/unit-tests.log" 2>&1)
UP=$(grep -c '^PASS' "$OUT/unit-results.txt" 2>/dev/null || true); UF=$(grep -c '^FAIL' "$OUT/unit-results.txt" 2>/dev/null || true); UP=${UP:-0}; UF=${UF:-0}
[ "$UP" -gt 0 ] || UF=$((UF+1))
log "scenario/protocol checks: $UP passed, $UF failed"; FAILS=$((FAILS+UF))

log "== Window checks (real TABTEST window, Mono + Xvfb, TABTAK's listeners as the target)"
WORK="$(mktemp -d)"; cp "$HERE"/tests/UiCheck/bin/Release/net48/*.exe "$WORK/"; mkdir -p "$WORK/home"
DISP=:$((80 + RANDOM % 9)); Xvfb $DISP -screen 0 1400x900x24 >/dev/null 2>&1 & XV=$!; sleep 1
(cd "$WORK" && HOME="$WORK/home" DISPLAY=$DISP timeout 240 mono UiCheck.exe "$OUT/ui" > "$OUT/ui-check.log" 2>&1)
WP=$(grep -c '^PASS' "$OUT/ui/results.txt" 2>/dev/null || true); WF=$(grep -c '^FAIL' "$OUT/ui/results.txt" 2>/dev/null || true); WP=${WP:-0}; WF=${WF:-0}
[ "$WP" -gt 0 ] || WF=$((WF+1))
log "window checks: $WP passed, $WF failed"; FAILS=$((FAILS+WF))

if [ -n "${TABTAK_EXE:-}" ] && [ -f "$TABTAK_EXE" ]; then
  log "== Live: TABTEST plays Salkhad patrol into the real TABTAK window"
  T="$(mktemp -d)"; mkdir -p "$T/home"; cp "$TABTAK_EXE" "$TABTAK_EXE.config" "$T/" 2>/dev/null; : > "$T/settings.ini"
  (cd "$T" && HOME="$T/home" DISPLAY=$DISP timeout 60 mono "$(basename "$TABTAK_EXE")" >/dev/null 2>&1 &); sleep 5
  (cd "$WORK" && HOME="$WORK/home" DISPLAY=$DISP timeout 50 mono UiCheck.exe --demo "Salkhad patrol" 3 40 >/dev/null 2>&1 &); sleep 22
  TW=$(DISPLAY=$DISP xdotool search --name '^TABTAK' | head -1); SW=$(DISPLAY=$DISP xdotool search --name '^TABTEST' | head -1)
  if [ -n "$TW" ]; then
    DISPLAY=$DISP xdotool windowmove "$SW" 700 250 2>/dev/null; DISPLAY=$DISP xdotool windowraise "$TW"; sleep 1
    eval "$(DISPLAY=$DISP xdotool getwindowgeometry --shell "$TW")"
    DISPLAY=$DISP xdotool mousemove $((X + WIDTH - 143)) $((Y + 31)) click 1; sleep 4    # TABTAK "Show all"
    DISPLAY=$DISP import -window root -crop ${WIDTH}x${HEIGHT}+$X+$Y +repage "$OUT/ui/tabtak-live.png"
    log "PASS  picture of TABTAK drawing the patrol: ui/tabtak-live.png (check it by eye)"
  else log "FAIL  TABTAK window did not open"; FAILS=$((FAILS+1)); fi
  sleep 25
fi
kill $XV 2>/dev/null; rm -rf "$WORK"

{
  echo "# TABTEST v$VER release check"; echo; echo "Run $(date -u '+%Y-%m-%d %H:%M UTC'). TABTAK parser source: \`$(basename "$(dirname "$(dirname "$TABTAK_SRC")")")\`."; echo
  echo "## Gate"; echo; echo '```'; cat "$OUT/gate.log"; echo '```'; echo
  echo "## Scenario and protocol checks"; echo; echo "Every message TABTEST makes is read by TABTAK's own CotParser, NmeaState, UdpFeed and TrackStore (compiled from TABTAK's source, unchanged)."; echo; echo '```'; cat "$OUT/unit-results.txt" 2>/dev/null; echo '```'; echo
  echo "## Window checks"; echo; echo '```'; cat "$OUT/ui/results.txt" 2>/dev/null; echo '```'; echo
  echo "## Not checked here"; echo
  echo "- Windows itself (checks run the same EXE under Mono on Linux). Dialogs (Open file, Save copy, Save log) and Notepad/Explorer opening are not clicked."
  echo "- Real Arma/ArmaTAK: formats are copied from TABTAK's tests and send_test_cot.py, which mirror ArmaTAK 1.1.1."
  echo "- Rob's Salkhad basemap under the picture (tile host not reachable from the build machine)."
} > "$REPORT"
if [ "$FAILS" -eq 0 ]; then log "GATE PASSED"; else log "GATE FAILED ($FAILS)"; fi
exit $FAILS
