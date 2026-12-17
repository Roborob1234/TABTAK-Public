# Third-party notices

## milsymbol

TABTAK's MIL-STD-2525C unit symbols and single-point tactical graphics were drawn with milsymbol 3.0.6
(https://github.com/spatialillusions/milsymbol) and are embedded in TABTAK.exe.

The MIT License (MIT)

Copyright (c) 2017 Måns Beckman - www.spatialillusions.com

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## Icon packs (separate works, not part of TABTAK)

From v0.9.25 TABTAK can load icon packs (ATAK-format iconsets) at run time from its Iconsets folder. No icon pack is
included in TABTAK.exe, and TABTAK contains no ATAK icons or ATAK code. The repository keeps the pack, as a separate
work under its own licence, in the `iconpacks/` folder (see `iconpacks/README.md`); nothing in that folder is built into TABTAK.

The **TABTAK icon pack from ATAK-CIV** (built by `tools/iconpack/build.py`) is a separate download that holds
ATAK-CIV's MIL-STD-2525C symbol images, unmodified, from https://github.com/deptofdefense/AndroidTacticalAssaultKit-CIV.
It is distributed under the GNU General Public License version 3, with the licence text (COPYING), a NOTICE naming the
source commit, and its source (the PNGs and the build script) inside the pack's zip. Icons for the pack come only
from that public GPL-3 GitHub source.

## Natural Earth

TABTAK's built-in world map (land, lakes, country borders, country and town names) is packed from
Natural Earth 1:50m and 1:110m vector data (https://www.naturalearthdata.com/,
GeoJSON from https://github.com/nvkelso/natural-earth-vector). Natural Earth is in the public domain.
"Made with Natural Earth. Free vector and raster map data @ naturalearthdata.com."

## Salkhad elevation

The built-in Salkhad elevation is a DTED level 2 tile (e036/n32) supplied by the project owner for this terrain.

## EGM96 geoid

The geoid table used to show heights above mean sea level is sampled from the EGM96 model
(US National Geospatial-Intelligence Agency, public domain), through the same egm96 crate ArmaTAK uses.

## Iceman ATAK Enhancements (Cole)

Radios > WaveRelay is a remote for the MPU-5 / Wave Relay of **ATAK Enhancements by Iceman**, by **Cole** (Steam
Workshop item 3746753189). Its design (16 talkgroups, TX1-TX4 slots, monitoring with ear and volume, frequency banks,
gateway, the simulated mesh with hops, quality and throughput) follows Cole's Wave Relay app, and the ArmaTAK side that
TABTAK talks to is a fork of his code. Both are used with Cole's permission, with credit to him. TABTAK contains none of
his art.

## ArmaTAK Markers icons

The Arma map marker icons (src/Resources/armaicons.bin, v0.9.12) are original drawings made for ArmaTAK
(ArmaTAK tools/markers), released under CC0 1.0 (https://creativecommons.org/publicdomain/zero/1.0/).
They contain no Bohemia Interactive or ATAK art. Arma 3 marker names are Bohemia Interactive's.

## World Magnetic Model (WMM 1985-2025)

The 9-line builder (v0.9.15) turns true bearings into magnetic ones with the World Magnetic Model 2025 coefficients
(US NOAA National Centers for Environmental Information and UK British Geological Survey, public domain), the same
coefficients ArmaTAK uses through the world_magnetic_model crate (MIT/Apache-2.0). src/Magnetic.cs is TABTAK's own
implementation of the model's equations.
From v0.9.22, src/Resources/wmm/WMM1985.COF to WMM2025.COF hold the coefficients of every WMM release from 1985 to
2025 (NOAA NCEI / BGS, public domain), the set DCS World uses for magnetic variation, so TABTAK can pick the model for a
date the way DCS does.
