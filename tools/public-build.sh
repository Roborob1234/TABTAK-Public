#!/usr/bin/env bash
# Public build of TABTAK (licence audit 2026-12-16). Builds TABTAK.exe with -p:PublicRelease=true and checks that
# none of the tester-only content is inside it:
#   - the DCS client certificate (tabtak-client.p12)      DCS imagery is cleared for the DCS-Arma trial testers only
#   - the built-in TAK account (tabtak-tak.p12/.txt/.cer)  a key in a public EXE opens the TAK Server to everyone
#   - the built-in map sources (DCS layers, Arma Sat)     DCS imagery; satellite textures extracted from terrain files
#   - the Salkhad DTED (salkhad-n32.dt2.gz)               terrain-derived elevation, not for public redistribution
# Ship the public EXE only when this ends with "PUBLIC BUILD OK". Run the release gate on the normal build as usual.
#   tools/public-build.sh <out-dir>
set -euo pipefail
HERE="$(cd "$(dirname "$0")/.." && pwd)"; OUT="$(mkdir -p "${1:-$HERE/public-build}" && cd "${1:-$HERE/public-build}" && pwd)"
dotnet build "$HERE/src" -c Release -p:PublicRelease=true -o "$OUT/obj-bin" -nologo -v q >"$OUT/build.log" 2>&1 || { echo "FAIL  build (see $OUT/build.log)"; exit 1; }
EXE="$OUT/obj-bin/TABTAK.exe"
# Resource names and embedded XML text are UTF-8 in the EXE; the restricted files are also looked for byte for byte.
python3 -I - "$EXE" "$HERE" <<'PY' || FAILS=1
import glob, os, sys
exe = open(sys.argv[1], "rb").read(); here = sys.argv[2]; bad = 0
for s in ["tabtak-client.p12", "tabtak-tak.p12", "tabtak-tak.txt", "tabtak-tak-ca.cer", "salkhad-n32.dt2.gz",
          "ArmaTakMap.mapsources.", "armatak-dcs", ":8448", "DCS_Syria", "Salkhad_Sat"]:
    hit = s.encode() in exe; bad += hit
    print(("FAIL  public EXE contains '%s'" if hit else "PASS  no '%s'") % s)
files = [os.path.join(here, "src/Resources", f) for f in
         ("tabtak-client.p12", "tabtak-tak.p12", "tabtak-tak-ca.cer", "salkhad-n32.dt2.gz")] + glob.glob(os.path.join(here, "mapsources/*.xml"))
for f in [f for f in files if os.path.exists(f)]:
    data = open(f, "rb").read(); probe = data[len(data)//2: len(data)//2 + 64]
    hit = len(probe) == 64 and probe in exe; bad += hit
    print(("FAIL  public EXE holds the bytes of %s" if hit else "PASS  no bytes of %s") % os.path.relpath(f, here))
sys.exit(1 if bad else 0)
PY
FAILS=${FAILS:-0}
[ $FAILS -eq 0 ] || { echo "PUBLIC BUILD FAILED ($FAILS)"; exit 1; }
cp "$EXE" "$OUT/TABTAK.exe"; rm -rf "$OUT/obj-bin"
echo "PUBLIC BUILD OK: $OUT/TABTAK.exe ($(sha256sum "$OUT/TABTAK.exe" | cut -c1-16)...)"
