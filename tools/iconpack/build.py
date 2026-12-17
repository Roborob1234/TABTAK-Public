#!/usr/bin/env python3
"""Builds the TABTAK icon pack from ATAK-CIV (GPL-3), a SEPARATE work from TABTAK.

    git clone --filter=blob:none --no-checkout --depth 1 https://github.com/deptofdefense/AndroidTacticalAssaultKit-CIV.git atak-civ
    (cd atak-civ && git sparse-checkout set --no-cone /LICENSE.md /atak/ATAK/app/src/main/assets/mil-std-2525c/ && git checkout main)
    python3 tools/iconpack/build.py atak-civ <pack-version> <out-dir>

Writes <out-dir>/TABTAK-IconPack-ATAK-CIV-<pack-version>.zip: an ATAK-format iconset (iconset.xml + PNGs) holding
ATAK-CIV's MIL-STD-2525C symbol PNGs exactly as they are in the ATAK-CIV source (not modified), with the GPL-3 text
(COPYING), a NOTICE naming the source commit, a README and this script. The PNGs are their own source form, so the
zip is the pack's complete Corresponding Source.

Rules:
  - Icons come ONLY from the public ATAK-CIV GitHub source (GPL-3), checked by the LICENSE.md test below.
  - The pack is never compiled or embedded into TABTAK.exe, and no ATAK code is copied into TABTAK.
  - The Android robot icon (Google, CC BY 3.0) is not included.
This script itself is distributed inside the pack under GPL-3, like the rest of the pack.
"""
import hashlib, os, re, subprocess, sys, time, uuid, zipfile

SRC_DIR = "atak/ATAK/app/src/main/assets/mil-std-2525c"
UID = str(uuid.uuid5(uuid.NAMESPACE_URL, "https://github.com/deptofdefense/AndroidTacticalAssaultKit-CIV/mil-std-2525c"))
NAME = "ATAK-CIV 2525C symbols (GPL-3)"
SIDC = re.compile(r"^[sg][a-z][a-z-][a-z-][a-z0-9-]{6}[a-z0-9-]{5}\.png$")


def main():
    repo, ver, out = sys.argv[1], sys.argv[2], sys.argv[3]
    commit = subprocess.check_output(["git", "-C", repo, "rev-parse", "HEAD"], text=True).strip()
    date = subprocess.check_output(["git", "-C", repo, "log", "-1", "--format=%cs"], text=True).strip()
    lic = open(os.path.join(repo, "LICENSE.md"), encoding="utf-8").read()
    if "GNU GENERAL PUBLIC LICENSE" not in lic or "Version 3" not in lic:
        sys.exit("LICENSE.md is not GPL-3: refusing to build")
    src = os.path.join(repo, SRC_DIR)
    names = sorted(n for n in os.listdir(src) if SIDC.match(n))
    if not names:
        sys.exit("no 2525C PNGs found")
    for n in os.listdir(src):
        if not SIDC.match(n):
            sys.exit("unexpected file in the 2525C folder (check its licence first): " + n)
    root = f"TABTAK-IconPack-ATAK-CIV-{ver}/"
    os.makedirs(out, exist_ok=True)
    path = os.path.join(out, f"TABTAK-IconPack-ATAK-CIV-{ver}.zip")
    iconset = (f'<?xml version="1.0" encoding="UTF-8"?>\n'
               f'<iconset version="1" name="{NAME}" uid="{UID}" skip_resize="false"/>\n')
    notice = f"""TABTAK icon pack from ATAK-CIV {ver}: GPL-3.0 (see COPYING). Source: github.com/deptofdefense/AndroidTacticalAssaultKit-CIV commit {commit[:12]}

What this is
  {len(names)} MIL-STD-2525C symbol images (PNG, 32x32) copied without modification from the ATAK-CIV source:
    https://github.com/deptofdefense/AndroidTacticalAssaultKit-CIV
    commit {commit} ({date})
    folder {SRC_DIR}/
  They are in the folder mil-std-2525c/ of this pack under their original file names.

Licence
  ATAK-CIV is distributed under the GNU General Public License version 3 (LICENSE.md in that repository, copied
  here as COPYING). Its README says that works created by U.S. Federal employees as part of their jobs are in the
  public domain in the United States, and are licensed under the GPL-3 where they are eligible for copyright.
  This pack as a whole is distributed under the GPL-3. There is NO WARRANTY, to the extent permitted by law.

Changes
  None to the images. Added by the pack: iconset.xml (ATAK iconset header so ATAK-style apps can load the folder),
  this NOTICE, README.txt and build.py (the script that made this pack, also GPL-3).

Source
  The PNG files are the source form of these images; this zip is the complete Corresponding Source of the pack.

Relation to TABTAK
  TABTAK (a separate program with its own terms) can load this pack at run time from its Iconsets folder. TABTAK
  contains none of these images and no ATAK code, and works without the pack. The pack is not an official TAK
  product and is not endorsed by the TAK Product Center or the U.S. Government.
"""
    readme = f"""TABTAK icon pack from ATAK-CIV {ver}

Install: copy this .zip (unzipped or not) into the Iconsets folder beside TABTAK.exe, e.g. C:\\TABTAK\\Iconsets\\,
then in TABTAK open Settings > Icon packs and press Reload (or restart TABTAK). With "Draw 2525C symbols from the
icon pack" on, units are drawn with these ATAK-style symbols; anything the pack lacks keeps TABTAK's own symbol.

Remove: delete the zip and press Reload.

Licence: GPL-3, see NOTICE.txt and COPYING. You may copy, share and change this pack under the GPL-3.
"""
    fixed = (2024, 10, 18, 0, 0, 0)
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        def add(name, data):
            zi = zipfile.ZipInfo(root + name, fixed); zi.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(zi, data)
        add("iconset.xml", iconset)
        add("NOTICE.txt", notice)
        add("README.txt", readme)
        add("COPYING", lic)
        add("build.py", open(__file__, encoding="utf-8").read())
        for n in names:
            add("mil-std-2525c/" + n, open(os.path.join(src, n), "rb").read())
    h = hashlib.sha256(open(path, "rb").read()).hexdigest()
    print(f"{path}: {len(names)} symbols, uid {UID}, ATAK-CIV {commit[:12]}, sha256 {h}")


if __name__ == "__main__":
    main()
