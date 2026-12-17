# 2525C unit symbols

TABTAK draws contacts with MIL-STD-2525C symbols rendered by [milsymbol](https://github.com/spatialillusions/milsymbol)
(MIT licence, `milsymbol-LICENSE.txt`). They are pre-rendered into `src/Resources/symbols.bin`, which is
embedded in the EXE, so TABTAK stays one file with nothing to install. ATAK's own icons are not used.

To regenerate (only needed to change size or the symbol set):

    npm install milsymbol@3.0.6 playwright
    node tools/symbols/render.js out 64          # every air, ground, equipment, installation, sea, subsurface
                                                 # and SOF symbol x friend, hostile, neutral, unknown
    python3 tools/symbols/pack.py out/symbols.json src/Resources/symbols.bin
