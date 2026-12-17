# Icon packs (separate works, not part of TABTAK)

Everything in this folder is a **separate work under its own licence**. None of it is compiled into or
embedded in TABTAK.exe, and TABTAK's own source is not under these licences. TABTAK only reads icon packs at
run time from the `Iconsets` folder beside TABTAK.exe (see the guide, *Icon packs*).

| Pack | Licence | What it is |
| --- | --- | --- |
| `TABTAK-IconPack-ATAK-CIV-1.0.zip` | GNU GPL version 3 | 3,292 MIL-STD-2525C symbols, unchanged, from [ATAK-CIV](https://github.com/deptofdefense/AndroidTacticalAssaultKit-CIV) commit 889eee292c43. sha256 `931f9b37d378e19d8f18937cbdd547a69c86b064c7b66ec71905a527899d93a8`. |
| `TABTAK-IconPack-ATAK-CIV-1.0/` | GNU GPL version 3 | The same pack unpacked: its source (`iconset.xml`, `mil-std-2525c/*.png`, `COPYING`, `NOTICE.txt`, `README.txt`, `build.py`). |

**To use it:** copy the zip into `C:\TABTAK\Iconsets` (or the folder `IconsetFolder=` names) and press
Settings > Icon packs > Reload icon packs.

**To rebuild it** from the ATAK-CIV source: `python3 tools/iconpack/build.py <atak-civ checkout> 1.0 <out-dir>`
(the script refuses to build unless that checkout's `LICENSE.md` is the GPL-3). Icons come only from that
GPL-3 source.
