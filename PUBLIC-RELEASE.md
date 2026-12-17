# TABTAK public and tester builds

TABTAK's code lives in the public repository **Roborob1234/TABTAK-Public** (from v0.9.37, Rob 2026-12-17). A plain
build from it is the **public build**. The unit's **tester build** adds a small set of private files from the
private repository **Roborob1234/TABTAK** (the *tester add-on*), whose build script lays them over a checkout of this
repository before building.

## In the tester add-on only (never in this repository)

| Content | Why |
|---|---|
| `src/Resources/tabtak-client.p12` (DCS map client certificate) | DCS Syria imagery is cleared for the DCS-Arma trial testers only. |
| `mapsources/*.xml` (DCS layers, Salkhad Sat/Topo built in) | DCS imagery, and satellite tiles made from terrain textures, are not for public redistribution. Terrain maps come from the terrain catalog instead. |
| `src/Resources/tabtak-tak.p12`, `tabtak-tak.txt`, `tabtak-tak-ca.cer` (built-in BLUFOR TAK account) | A key in a public EXE lets anyone onto the TAK Server. Public users enrol or get an account from the Arma server. |
| `src/Resources/salkhad-n32.dt2.gz` (Salkhad DTED) | Elevation derived from a terrain; not for public redistribution. Users can still load DTED from their own Elevation folder. |

These paths are in `.gitignore`, so a tester checkout can't commit them here by mistake. The build decides by
itself: when `src/Resources/tabtak-tak.p12` is missing it builds with `PublicRelease=true` (`-p:PublicRelease=...`
overrides). The app handles their absence: no built-in map sources are written, the "Use built-in Salkhad DTED"
button and the "Built-in BLUFOR account" section are hidden, and a `tabtak-tak.p12` / `tabtak-client.p12` beside the
EXE still works for anyone who is given one.

## Checks

- `tools/release-check.sh <version> <out>` runs on either build. In a public build the checks of add-on content are
  listed as SKIP; everything else must pass.
- `tools/public-build.sh <out>` builds the public EXE and proves none of the add-on content is inside it.
- Every release bumps `latest.json` (the update checker reads it from this repository's main branch); the gate fails
  when its version is not the release's.

## Still to do around the public release

- Revoke and re-issue the DCS client certificate (its CA too) and the built-in TAK account. The old keys are in
  earlier tester builds and in the private repository's history.
- On the tile server, the public catalog (`terrains.json`) must not list the `<world>_Sat` layers, and the Sat tiles
  must sit behind the tester login.
- The ATAK-CIV icon pack (`iconpacks/`) is a separate work under the GPL-3; it is never built into the EXE.
