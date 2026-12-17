#!/usr/bin/env bash
# Builds src/Resources/tabtak.ico (16-256 px) and tools/icon/png/ from the SVG sources.
# Sizes up to 32 px use tabtak-small.svg (no wordmark), the rest tabtak.svg. Needs node + Playwright + Pillow.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; OUT="$HERE/png"; mkdir -p "$OUT"
node "$HERE/render.js" "$HERE/tabtak-small.svg" "$OUT" 16 20 24 32
node "$HERE/render.js" "$HERE/tabtak.svg" "$OUT" 40 48 64 128 256 512
python3 "$HERE/pack_ico.py" "$OUT" "$HERE/../../src/Resources/tabtak.ico"
