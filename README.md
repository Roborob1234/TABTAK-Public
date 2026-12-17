# TABTAK (v0.9.37)

A small Windows Cursor-on-Target (CoT) client for Arma 3. It listens for the CoT that the
**ArmaTAK** mod sends and draws it on a map, and it runs as an app inside **Rabbit Field Tablet**.

- Windows 10/11, .NET Framework 4.8 (already part of Windows). One EXE, no installer.
- Runs at normal user level, so Field Tablet can host it.
- `TABTAK-<version>-Guide.pdf` explains every button, with screenshots.

**New name:** from v0.6 the app is **TABTAK** (it was ArmaTAK Map). See *Moving from ArmaTAK Map*.

**New in v0.9.37:** **update checker** (Rob: "add a checker to TABTAK to confirm it's the latest version"). TABTAK reads `latest.json` from the public TABTAK repository (`UpdateUrl=`, default `https://raw.githubusercontent.com/Roborob1234/TABTAK-Public/main/latest.json`; a GitHub `releases/latest` answer works too) 5 s after it starts and once a day (`UpdateCheck=`, on by default). When a newer version is out, a banner says so and opens Settings > **Check for updates…**, which shows the new version, its notes and **Open the download page**. Nothing is downloaded or installed. The check is https only (http only on this PC, for tests), the answer is capped at 64 KB and only https pages are opened. **Every release must bump `latest.json`**: the release gate fails when its version is not the release's.

**New in v0.9.36:** **maps for every terrain, from the Maps page** (Rob: "My TABTAK only has the DCS and Salkhad imagery, where is the imagery for the other maps?"). The Maps page lists only the terrain ArmaTAK last reported, and another terrain's maps were downloaded only once ArmaTAK reported it, so the satellite and topo maps of the 31 other terrains on the map server stayed hidden until you loaded them in Arma. Maps > **Maps for other terrains…** now lists every terrain on the map list (`TerrainCatalog=`, tiles.clearedhot.ca) and on this PC. Pick one to download its map sources and see its maps (satellite first); a map picked there goes up, zooms to its imagery and stays until ArmaTAK reports another terrain.

**New in v0.9.35:** **pilot video on the aircraft icon** (Rob: "ensure the pilot's stream is attached to their CoT icon"). TABTAK reads ATAK's video feed detail (`<__video><ConnectionEntry/></__video>`, or the older `<__video url>`) on any item: ArmaTAK (from 17 December 2026) puts a pilot's or gunner's TGP stream on their aircraft from the CBA settings **ArmaTAK > TGP video** (per-player **My TGP video URL**, the aircraft's Eden **Video URL**, or the server's **TGP video URL template** with `{id}` = Steam ID). The item's page starts with **▶ Watch video**, shows the address and has **Copy video address**; right-click / long-press the aircraft for **▶ Watch video**. There is no video window in TABTAK yet: it opens the stream in VLC, else ffplay.exe (beside TABTAK.exe or on PATH), else Windows' handler; `VideoPlayer=` in settings.ini picks the player. Only network stream addresses (rtsp/rtsps, rtmp/rtmps, srt, udp, rtp, http/https, numeric port, no spaces or quotes) are opened; anything else on the network is ignored. When ArmaTAK gives your own position a stream and TABTAK is linked to a TAK Server, your PLI carries it so ATAK/WinTAK users can open it from your icon.

**New in v0.9.34:** a **MEDEVAC / CASEVAC request** tool (Rob: "Add a MEDEVAC/CASEVAC tool"). ≡ menu > **MEDEVAC** (pin it to the top bar if you like) opens a 9-line form: **MEDEVAC** or **CASEVAC**, a title (the label on the map), line 1 pick-up site (**Place on map** / **Use my position**; MGRS and elevation in ft MSL from the elevation data), 2 frequency and call sign, 3 patients by precedence and 5 by type and 8 by nationality (tap **+** / **−**, no typing), 4 special equipment, 6 security, 7 marking, 9 terrain, an optional HLZ brief (obstacles, winds, friendlies, enemy, remarks) and up to 8 **ZMIST** casualty cards. **Send** sends it in ATAK's own form (type `b-r-f-h-c` with `<_medevac_>`, attribute names as ATAK-CIV writes them), so ATAK and WinTAK open it as their MEDEVAC 9-line; it is kept with your markers, can be edited and sent again, and **Delete request from all maps** takes it down everywhere. Requests from others (ATAK, WinTAK, TABTAK) show as a red cross on a white square, pop a toast (tap it to open), and their details page reads all nine lines, the HLZ brief and the ZMIST cards out. Without a TAK Server it goes to ArmaTAK, which draws it on the Arma map (CCP marker) and passes it to the other players' devices (ArmaTAK from 16 December 2026, PRs for `b-r-f-h-c`).

**New in v0.9.33:** MGRS grid lines and **Go to** (Rob, feature report item 2). The **MGRS grid** tool (on the top bar after Range & bearing, also Maps > MGRS grid) draws grid lines every 100 km, 10 km, 1 km or 100 m, the finest that keeps them at least 70 px apart as you zoom; further out it draws the grid zones (6° x 8°) and names them (37S). Grid zone edges are thickest, 100 km lines next, and lines at ten times the spacing a little heavier. Eastings are labelled along the top under the top bar and northings down the right edge with the figures that change at that spacing (34 at 1 km, 345 at 100 m), and at 100 km and 10 km each 100 km square's letters (FS) sit in its middle. Lines are cut at the UTM zone edges, so both zones' grids show where a terrain crosses one. Colour: white (default), black, yellow or cyan on the Maps page. On/off and colour are saved (`MgrsGrid=`, `GridColour=`; `SettingsVersion=12` puts the tool on an older top bar once). **Go to** (≡ menu, Maps page, or tap the grid readout at the bottom left) takes a full grid (`37S FS 12345 67890`, 0 to 10 figures, spaces optional), a grid without its zone (`FS 123 678`) or just its figures (`1234 5678`: the square nearest your own position, or the map centre with none), decimal lat/lon (`32.4512, 36.6012`, `32.45N 36.6E`) or degrees/minutes/seconds (`32°27'04"N 36°36'04"E`). The map stops following you, centres on the middle of the square the grid names, zooms to show it, outlines the square in pink and marks the middle; the page shows the grid, lat/lon, elevation in ft MSL and range and bearing from you, with **Show it again**, **Drop a marker here** and **Clear**. Anything else is looked up as a callsign or marker name on the map (any case): one match opens its details, several are listed. The Norway/Svalbard zone exceptions are not drawn as grid lines (no Arma terrain is there).

**New in v0.9.32:** an **Emergency / TIC alert** (Rob: "Add the TIC alert button"). The red **Emergency** button (on the top bar, next to ≡; also in the menu) opens a page with **Troops in contact (TIC)**, **911 Alert** and **Ring the bell**. Choosing one asks you to confirm (**Send TROOPS IN CONTACT** in red, or **Back (send nothing)**), so a stray tap in the tablet never sends one. The alert goes out in ATAK's own form (uid `<your uid>-9-1-1`, types `b-a-o-opn` / `b-a-o-tbl` / `b-a-o-pan`, `<emergency type="In Contact">`), so ATAK, WinTAK and other TABTAKs show it as an emergency; it is repeated every 5 s with your position (ATAK alerts go stale after 10 s) until you press **Cancel my alert**, which sends ATAK's cancel (`b-a-o-can`). While yours is out a dark-red banner says so and the button flashes. It goes to the TAK Server when you are on one, and always to ArmaTAK, which passes it to the other players on your side (ArmaTAK with the emergency relay). **Alerts from others** (from ATAK, WinTAK or TABTAK) get a flashing red banner each with the sender, range and bearing (tap it to centre the map on them and open their page; **×** takes the banner down on your tablet only), a pulsing red ring on the map, a sound, and a list on the Emergency page. They go when the sender cancels, or after 5 minutes with no update. `SettingsVersion` 11 puts the button on a top bar saved by an older version once.

**New in v0.9.31:** a **layer filter** (≡ menu > **Layer filter**, or pin it to the top bar). One page of switches takes whole kinds of map content off the map: by side (friendly, hostile, neutral, unknown, from the CoT type or the 2525C symbol) and by kind (players on ATAK/WinTAK/tablets, AI units and vehicles, your own markers and drawings, others' markers and 9-lines, others' drawings and tactical graphics, Arma map markers, other mods' markers from ArmaTAK's marker API, one switch per mod as well, and SPIs), plus trails, labels and every map layer of a running plugin. An item is drawn only when both its side and its kind are on; you are always drawn, and so is whatever you select. Hidden items can't be tapped and are left out of Show all. What is hidden is saved at once (`HiddenLayers=` in settings.ini) and is back after a restart. While anything is hidden, an orange pill under the zoom buttons says how many items (e.g. "12 hidden"); tapping it opens the filter, where **Show everything** turns it all back on. Hiding only takes things off your own map: nothing is deleted or sent. Other mods' markers need ArmaTAK with the marker API's mod tag (`<__armatak api="<mod>"/>`, ArmaTAK PRs 64/65).

**New in v0.9.28:** plugins (Rob: "add to the UI of TABTAK just like ATAK"). Other modders can now add tiles, pages, map layers, right-click entries and details-page buttons to TABTAK without its source. A plugin is a separate program (any language; the free MIT **TABTAK Plugin SDK** has a C# library and a Python module) in a folder under **Plugins** beside TABTAK.exe (`PluginFolder=` to move it) with a `plugin.json`. TABTAK starts it hidden and talks to it over a local connection with a one-time key; TABTAK draws everything the plugin asks for, so it works on the Rabbit tablet. Every plugin is **off until you turn it on** in **Settings > Plugins**, which shows what it asks to do (see your position, see contacts, read or send chat, send markers, move the map). Turning it on approves its files as they are: if a file changes it turns itself off until you turn it on again. A plugin never gets TABTAK's TAK Server login, certificates or settings, can't send as you, can't overwrite or delete markers it didn't send, and can't send ArmaTAK control messages. Units can lock plugins to a list (`PluginsApprovedOnly=true` + `plugins-approved.txt`). See the SDK guide PDF and `sdk/` for the protocol and an example (Range rings).

**New in v0.9.27:** publish a data package to the mission (Rob). Every import asks first: **Open locally** (this map only) or **Open and publish to** a TAK Server Data Sync mission (one button per mission the account can write to, the side's first; Zeus only into Zeus missions). Publishing opens the package here, sends every item over the stream with `<marti><dest mission>` (original CoT kept, times refreshed, stale a year on; KML items written as TABTAK markers/shapes), then uploads the package file (`POST /Marti/sync/upload`) and adds it to the mission's files (`PUT /Marti/api/missions/<name>/contents` with its hash). Without a TAK Server link the choice says to connect first. The Data packages page has **Publish to** *mission* for packages already open.

**New in v0.9.25:** icon packs (Rob: ATAK's icons as a separate GPL-3 pack, TABTAK stays closed). TABTAK loads ATAK-format iconsets (.zip or folder with an `iconset.xml`) at run time from the **Iconsets** folder beside TABTAK.exe (`IconsetFolder=` to move it). A pack's 2525C symbols (files named by SIDC, e.g. `sfgpuci--------.png`) replace TABTAK's built-in milsymbol symbols for those units (**Settings > Icon packs > Draw 2525C symbols from the icon pack**, `IconPackSymbols=`), trimmed and drawn the same size; anything a pack lacks keeps the built-in symbol. Markers that carry `<usericon iconsetpath="uid/group/file.png">` for an installed pack are drawn with that icon. TABTAK ships no pack and contains no ATAK icons or code; the separate **TABTAK icon pack from ATAK-CIV** (GPL-3, built by `tools/iconpack/build.py` from the ATAK-CIV GitHub source) carries its own licence, notice and source.

**New in v0.9.24:** **Report a bug** (≡ menu, or Settings > About), for Rob's weekly bug review. Players say what happened, how to make it happen again and what they expected; TABTAK adds its version, Windows, the feeds and when each last received, the TAK Server state, terrain and maps, window size, its log files (always attached), the settings file with passwords and keys taken out, and a picture of the map without the panel. **Save report and open GitHub** saves `%LOCALAPPDATA%\TABTAK\bugreports\TABTAK-bug-<time>.zip` (report.md, screenshot.png, logs/tabtak.log and tabtak.1.log), shows it in Explorer and opens a filled-in new issue titled `[Bug] …` on `BugReportRepo=` (default Roborob1234/TABTAK); the player signs in, drags the zip in and submits. TABTAK sends nothing itself and has no GitHub token built in. Issues carry the `<!-- tabtak-bug-report v1 -->` marker so the weekly review finds them. An error on the window's thread no longer shows .NET's error box: TABTAK keeps running, writes `last-crash.txt` and shows a banner that opens a report with the error; a crash that closed TABTAK is offered once at the next start. Text boxes now take Ctrl+V. **Publish** (Rob): a marker's or shape's **Add to Arma** button is now called **Publish**. **Auto-publish markers** (Settings, Rob): on (default, as before) every marker and shape placed also goes into the side's TAK Data Sync mission; off, it goes out live only and into the mission when **Publish** is pressed on its page (`AutoPublish=true|false`; marks already in the mission, listed in `mission-items.txt`, stay updated on move/rename/recolour and are taken out on delete). **New log file:** TABTAK writes `%LOCALAPPDATA%\TABTAK\logs\tabtak.log` (UTC time, INFO/WARN/ERROR): start-up and Windows, ports and the first packet from each sender, refused and unreadable packets, new items and deletes (at most 100 new items listed a minute), what went stale, what was sent to ArmaTAK (type, uid, name; never chat text), TAK Server and Data Sync state, terrain and map changes, banners, message boxes and errors. The last run's log is kept as `tabtak.1.log`; a log over 2 MB rolls over the same way. Settings > About shows the path and has **Open the log folder**.

**New in v0.9.23:** marks on the map never go stale (Rob). Markers, shapes, routes, tactical graphics, 9-lines and Arma map markers stay until someone deletes them (and no longer fade after a minute); only users and units (positions with a track: ArmaTAK units, ATAK/WinTAK users, UAVs) and laser spots go away when their sender stops updating. A mark left by someone who has gone can be taken off your own map with **Remove from this map** on its details page (or Clear contacts). Marks TABTAK sends now carry a stale time a year ahead, so ATAK and WinTAK keep them too. Needs nothing from ArmaTAK; ArmaTAK's matching change (marks sent with a year's stale) keeps them on ATAK/WinTAK as well.

**New in v0.9.22:** magnetic bearings, worked out the way DCS World does (Rob). Settings > **Bearings** switches bearings and headings between true (°T, the default) and magnetic (°M): the range & bearing readout, the course in the own-position box, and Course / From me / Lased by on details pages. Declination comes from the NOAA World Magnetic Model files DCS itself ships (`DCS World\Data\MagVar\COF`, WMM 1985 to 2025), picked for the date the way DCS does: the newest model at or before it. Type the DCS mission date on the Bearings page (`MagneticDate=YYYY-MM-DD`, empty = today) so TABTAK matches the DCS cockpits. The 9-line stays magnetic and uses the same date; with no date it is WMM-2025, as in ArmaTAK. Settings: `Bearings=true|magnetic`, `MagneticDate=`.

**New in v0.9.21:** the map sources for Salkhad (Satellite, Topo) and the four DCS layers (DCS Syria Satellite and Map, Salkhad Satellite + DCS, Salkhad Topo + DCS) are built into TABTAK.exe. Every start writes them into `%LOCALAPPDATA%\TABTAK\mapsources` (only when missing or changed), so a tester who copies just TABTAK.exe still gets the DCS layers on the Maps page. Your own map sources are left alone.

**New in v0.9.20:** plan without joining Arma. TABTAK has the unit's BLUFOR TAK Server account built in (a client certificate for `armatak-blufor` on tak.clearedhot.ca, no password) and connects with it by itself whenever it is not fed by an Arma mission: markers, drawings, chat and the BLUFOR Data Sync mission all work from TABTAK on its own. In a mission, the account ArmaTAK hands out for your slot takes over; if the mission hands out none, TABTAK leaves the server (setting `TakBuiltIn=outside`), so a player on another side never sees BLUFOR's picture. `TakBuiltIn=always` also uses it in such missions, `off` never. A `tabtak-tak.p12` / `tabtak-tak-ca.cer` / `tabtak-tak.txt` beside TABTAK.exe replaces the built-in account (make one with `tools/tak/make-builtin.sh`). **Anyone with TABTAK.exe can use this account**: to cut it off, remove the user from ARMATAK_BLUFOR (or disable it) in LLDAP.

**New in v0.9.19:** TABTAK opens on the satellite map you had up last. With none chosen yet, it prefers the one with the DCS map around the Arma imagery (e.g. Salkhad Satellite + DCS) over the plain one. Before, every start swapped in the plain Salkhad Satellite map.

**New in v0.9.18:** the own-position box in the bottom right no longer shows the ground height (Rob). Ground elevation is still on a contact's details page.

**New in v0.9.17:** dragging the map inside the **Rabbit Field Tablet** with Arma in front now follows the pointer smoothly. The tablet posts mouse moves with the held button in the message, and TABTAK now reads it from there instead of from Windows' key state (which never sees the button while Arma has focus). TABTAK's drawn pointer also stays on screen instead of flickering away after every move.

**New in v0.9.16:** an **app icon** in the TAK style (dark tile, green ring, white self arrow, TABTAK name). It shows on TABTAK.exe in Explorer, the title bar and taskbar, and on the Rabbit Field Tablet desktop (the tablet uses the EXE's own icon). Source and build script in `tools/icon/`.

**New in v0.9.15:** a **CAS 9-line builder** (≡ menu > **9-line**, **right-click or long-press a hostile** > **9-line on this…**, or **9-line on this…** on a hostile, marker or SPI page).
Build the 9-line on the map and send it in ATAK-MIL's own CoT form (the target marker carrying a `<nineline>` element,
plus its IP and egress points): ArmaTAK fills your BCE 9-line page (setting *ATAK 9-lines into BCE*), ATAK-MIL users
can open it, ATAK and WinTAK show the target, IP and egress. Headings are magnetic (WMM2025, like ArmaTAK); line 4
is ft MSL from the terrain's elevation data. A 9-line from ATAK-MIL is read out on its target's page.

**New in v0.9.14:** Radios > Harris names the audio output in plain words: **Headset (top)** and
**Speaker (int)** (ACRE's TOPAUDIO and INTAUDIO).

**New in v0.9.13:** fixes from the 7 Dec test. The TAK Server login works with TAK Server 5.8 (the certificate
request is now sent as PEM text, named after the account). **Add to Arma** no longer shows a popup when it works.
The MPU-5 no longer shows under Radios > Harris (it has its own WaveRelay page).

**New in v0.9.12:** Arma map markers look like Arma markers. NATO and Metis Marker symbols show as 2525C units
with echelon, HQ and reinforced/reduced, NATO Markers+ show as 2525C graphics, and every other marker shows as its
Arma icon in the marker colour (built in; ATAK/WinTAK use ArmaTAK's *ArmaTAK Markers* iconset). A marker's page can
make it an **Arma unit** or one of Arma's hand-drawn **Arma markers**. Needs ArmaTAK with the marker map.

**New in v0.9.11:** on a TAK Server, TABTAK joins your side's Data Sync mission and draws what is in it, so graphics
built before a session reach everyone who joins later; your markers and shapes go into that mission too.

**New in v0.9.9:** **Radios > WaveRelay** drives the MPU-5 from Cole's Iceman ATAK Enhancements. Pick a TX slot
(TX1-TX4) and a talkgroup (TG1-TG16) and press **SET TX**; **MONITOR**, **EAR L / BOTH / R** and **VOL − / +** set how you hear
each talkgroup; the bank keys change the frequency bank (each bank keeps its own slots and monitor list); **GATEWAY**
switches gateway on or off. **Mesh** lists every Wave Relay node (players, ground spikes, SATCOM, aircraft) with hops,
quality and throughput; tap one to show it on the map. You still talk with the MPU-5 TX1-TX4 keys in Arma. Needs
ArmaTAK with Wave Relay (Addon Options > ArmaTAK > MPU-5 Wave Relay on TABTAK). If Cole's own Wave Relay is loaded
(with cTab and BCE) ArmaTAK drives his; without it, ArmaTAK runs its fork of his code. The Wave Relay design and code
are Cole's, used with his permission.

**New in v0.9.8:** only this PC can send to TABTAK. CoT from other computers is refused unless you allow them:
the Network page shows what was refused with an **Allow** button, or list them in `AllowedSources=` (`any` = everyone, as
before). The SA multicast option still takes everyone's positions and markers. Other hardening: at most 50 events per
packet, 2,000 points per drawing and 5,000 live contacts; map XMLs from the map list must come over https from the
list's own server; tiles over 4 MB or 1024 px are refused; damaged MBTiles can no longer hang TABTAK; data-package maps
are checked and never replace a different map of the same name. Map tiles cached more than 30 days ago are downloaded
again (`TileMaxAgeDays=`), and the tile cache is kept under 2 GB (`TileCacheMB=`). TABTAK also tells ArmaTAK when it is
on a TAK Server, so ArmaTAK's own chat and marker relays stop sending those players the same thing twice.

**New in v0.9.7:** safer network input. A TAK Server account (from ArmaTAK) is taken only from this PC or from the
ArmaTAK that sends your own position, so another machine on the LAN can't point your tablet at its own server. Terrain
names from the network must be plain names (letters, digits, `_`, `-`), settings values can no longer add lines to
settings.ini, and a map XML's `tileType` must be a plain file extension. Nothing changes for normal use. The chat page
no longer says the cTab mod is needed.

**New in v0.9.6:** TABTAK stays fast in a big window. The imagery, world map and hillshade are drawn once and reused
while contacts move and the map follows you, instead of being drawn again for every frame (which cost more the bigger
the window). Panning only redraws them when the view moves past a margin. `TABTAK.exe --bench` times frames at
1024x640, 1920x1080 and 4K with your imagery and writes `bench.txt` beside the EXE.

**New in v0.9.5:** TABTAK opens on satellite imagery: every start it puts up the satellite map for the last terrain
ArmaTAK reported (a map named `<terrain>_Sat`, e.g. `Salkhad_Sat.xml`), whatever map was up when you closed it. Terrains
with no satellite map keep their map. **Maps > Open on satellite imagery** (`StartOnSatellite=`) turns it off.

**New in v0.9.4:** a **TAK Server** tile on the main menu. TABTAK links to a TAK Server with the account ArmaTAK hands out
for your side or Zeus slot, or one you type in, and then sends position, markers, drawings and chat through the server.

**New in v0.9.3:** players turning in place show their heading (ArmaTAK sends a unit's facing as its course, so its
heading line is drawn even when standing still; other EUDs keep the 0.3 m/s rule). Own position over NMEA uses `$--HDT`
true heading when it comes.

**New in v0.9.2:** Contacts lists only the other TAK endpoints you can message (contacts with a chat endpoint, which
ArmaTAK gives players with player chat on, plus ATAK/WinTAK), not AI units, hostiles, markers or yourself.

**New in v0.9.1:** elevation follows the terrain. With `Elevation=terrain` (the default) TABTAK loads the DTED for the
terrain ArmaTAK reports from `ElevationFolder` (empty = `Elevation` beside TABTAK.exe, e.g. `C:\TABTAK\Elevation`):
one sub-folder per lower-case worldName (`<world>/DTED/eXXX/nYY.dt2`) plus `index.json` (cells and bounds per terrain).
One terrain at a time (terrains share 1-degree cells), multi-cell terrains joined into one grid; with no terrain name
the terrain is picked by position. Salkhad, or no terrain yet, uses the built-in Salkhad DTED. The DTED pack is read
from disk and is not part of TABTAK.

**New in v0.9.0:** **Radios** on the main menu. **Harris** is a KDU-style panel for your ACRE2 radios (all of them,
5 or more): channel and net name, frequencies, volume, ear, audio source, active radio, ACRE's alternate PTT keys 1-3
and a TX light. It talks to ArmaTAK's radio bridge (private CoT `y-a-r-s` / `y-a-r-l` in, `y-a-r-c` commands out to the
chat input port); ArmaTAK accepts commands only from your own device. Keying and power stay in Arma (ACRE has no API
for them). **WaveRelay** (MPU-5) came in v0.9.9.

Also in v0.9.0: **2525C tactical graphics** (`<__milsym id>` drawings from ArmaTAK or the APP-28 CoT builder) are drawn
as the graphic (axis outline, block, delay, retain, screen, labelled phase lines and areas, 198 single-point graphics,
dashed when planned), and your own markers keep their "mine" status when ArmaTAK's marker relay sends copies back.

**New in v0.8.11:** tap an SPI and choose **Drop marker here** to mark the laser spot. It is a normal Drop
marker: sent to the Arma map, kept as yours, with its own page.

**New in v0.8.10:** SPIs (laser spots, CoT `b-m-p-s-p-i`) are drawn with TABTAK's own SPI symbol and a white
line back to the lasing platform (the SPI's `<link uid=.. relation="p-p">`), and `<hideLabel/>` is honoured.
The ArmaTAK update sends each team contact's SPI on the direct CoT feed, linked to that contact.

**New in v0.8.9:** maps follow the Arma terrain. ArmaTAK (with the terrain-name update) sends the loaded
terrain's worldName; TABTAK puts up the map made for it and lists only that terrain's maps. A map belongs to a
terrain by its file name, `<worldName>_<Layer>` (e.g. `altis_Topo.xml`, `Salkhad_Sat.mbtiles`). When this PC
has none, TABTAK downloads the XMLs listed for the terrain in `TerrainCatalog=` (default
https://tiles.clearedhot.ca/armatak/terrains.json). **Maps → Advanced settings…** (bottom) imports your own
XML, imagery, MBTiles, tile folder or elevation and lets you pick any map, even another terrain's
(`TerrainMaps=false` turns the filter off).

**New in v0.8.8:** **Shapes** on the top bar (after Drop marker): circle, rectangle, ellipse, polyline and
free draw, all drawn with taps (free draw: tap, move the pointer, tap; dragging works too). It starts with the
last shape used (`Shape=` in settings.ini). Shapes are sent to ArmaTAK in ATAK's form (u-d-c-c, u-d-c-e,
u-d-r, u-d-f), drawn on the Arma map, kept between sessions, and can be moved, renamed, recoloured or deleted
from all maps on their page. Also: the cursor over the map is a small black + crosshair (the tablet pointer
too), the range and bearing line is thinner and a darker amber, and a marker's page starts with **Move…** and
**Add to Arma** side by side. Rob's Salkhad DTED level 2 is built in and is the default elevation
(`Elevation=builtin`), and **Open elevation** now opens DTED (.dt0/.dt1/.dt2) as well. Circles and ellipses show at full size in Arma with the ArmaTAK fix f1c9673
(branch feature/player-chat-relay); older ArmaTAK draws them at half size.

**New in v0.8.7:** a world map (coastlines, country borders and names, towns) is drawn behind your
imagery, so zooming out past it no longer shows a black screen. It is built in and works offline (Natural
Earth, public domain). Your imagery's coverage is outlined in light blue; when you are zoomed out past it or
looking somewhere else, a hint at the bottom says so and tapping it goes back. **Maps → Zoom to imagery**
does the same. Both the world map and the outline can be turned off on the Maps page (`WorldMap=`,
`ImageryOutline=`). The world data is rebuilt with `tools/basemap/pack.py`.

**New in v0.8.6:** in a chat conversation only the messages scroll. The input box, Send and the quick
messages stay pinned at the bottom. Scroll with the wheel, by dragging, or with the ▲ ▼ buttons; **Latest ↓**
jumps back to the newest. New messages don't pull you down while you read back.

**New in v0.8.5:** the range and bearing readout now sits bottom left, just above the grid readout.
**Settings → Range & bearing readout** puts it back beside the cursor instead (remembered, `RangeBearingLabel=`).

**New in v0.8.4:** **Range & bearing** on the top bar (after Drop marker). While it is on, a yellow line
runs from your own position to the cursor (or the tablet pointer) with its bearing in degrees true and the
range, e.g. "090°T  1.00 km". On or off is remembered between sessions (`RangeBearing=` in settings.ini).

**New in v0.8.3:** the version number is shown in the window title ("TABTAK 0.8.3"), at the bottom of
the ≡ menu, in **Settings → About** (with the path of the running EXE), in the "waiting for ArmaTAK"
hint, and in Explorer under TABTAK.exe → Properties → Details. TABTAK also always opens locked to your own
position: it centres on the first fix and follows you until you pan; the locate button locks it again.

**New in v0.8.2:** TABTAK draws its own pointer inside the tablet. The tablet's pointer is drawn behind
hosted Windows apps, so it was hidden over TABTAK. TABTAK's pointer shows while Arma has focus or when the
tablet passes the mouse on, and not on the plain desktop. **Settings → Tablet pointer** (or `Pointer=` in
settings.ini) switches it between auto, always and off.

**New in v0.8.1:** "Add to Field Tablet" writes the same kind of entry as the tablet's own
**Add Windows app** (a `custom_` entry), which the tablet launches. It reuses TABTAK's existing tablet entry
if there is one and never touches entries for other programs. Starting TABTAK no longer changes tablet
entries at all. If v0.8 broke your tablet entry, click **Add to Field Tablet** once.

**New in v0.8:** contacts drawn with MIL-STD-2525C symbols (rendered by the MIT-licensed milsymbol
library, built into the EXE; ATAK's own icons are not used), every altitude and elevation in feet
above mean sea level (ft MSL).

**New in v0.7:** chat with the other players (All Chat Rooms or one player) through ArmaTAK's
player chat relay: no cTab, nothing in Arma's chat. Needs the ArmaTAK version with **Player chat
(no cTab needed)** in its Addon Options. See *Chat*.

**New in v0.6:** MBTiles basemaps (Maps → Open MBTiles file…, built-in reader, no install) and
markers you drop on this map appear on the Arma map through ArmaTAK.

**New in v0.5:** the side panel shows inside Rabbit Field Tablet (in v0.4 it was blank there), the
map always fills the window, labels no longer overlap, and each release passes an automatic
release check (see Build).

## Moving from ArmaTAK Map

1. Close ArmaTAK Map. Put `TABTAK.exe` and `TABTAK.exe.config` in `%LOCALAPPDATA%\TABTAK\` and run it once.
2. On first start TABTAK copies your settings, markers, map sources and data packages from
   `%LOCALAPPDATA%\ArmaTAK CoT Map\`, and moves the tile cache. Paths in the settings that pointed
   into the old folder are changed to the new one. A banner says what moved, and `migrated.txt` records it.
3. Click **Add to Field Tablet** in TABTAK. The old "ArmaTAK CoT Map" tablet entry is left alone; remove
   its tile in the tablet once TABTAK works.
4. Once TABTAK works, delete the old `%LOCALAPPDATA%\ArmaTAK CoT Map\` folder. Nothing is deleted for you.

## Quick start

1. Copy `TABTAK.exe` (and `TABTAK.exe.config`) to a folder, for example
   `%LOCALAPPDATA%\TABTAK\`.
2. Run it once and click **Add to Field Tablet**. This writes one entry in
   `%LOCALAPPDATA%\Rabbit Field Tablet\Applications\`, in the same form as the tablet's own
   **Add Windows app** (`custom_` and 24 hex digits, pointing at wherever this `TABTAK.exe` is). If TABTAK
   already has an entry there, it is reused and pointed at this copy. Entries for other programs are never
   changed. You can also add TABTAK with the tablet's own **Add Windows app**. In the tablet, reopen Start
   or the app folder and install **TABTAK** from the App Library. (Or run `TABTAK.exe --register`.)
3. Start a mission with ArmaTAK loaded. ArmaTAK sends to TABTAK by itself once the briefing ends
   (ArmaTAK setting *Tablet map > Connect at mission start*, on by default). Picking **Connect to
   EUD** in ArmaTAK's ACE menu moves the feed to a phone; **Disconnect from EUD** brings it back.
   With an older ArmaTAK, use **ACE self-interaction > ArmaTAK > Connect to tablet map**, or
   **Connect to EUD** with address `127.0.0.1`, GNSS port `4349` and CoT port `4242`.
4. Your marker (blue with a red ring) appears, then your team, their vehicles, UAVs and the map
   markers you can see.

To test without Arma: `python tools/send_test_cot.py` plays a squad, a vehicle, a helicopter,
markers and drawings near 39.85 N 25.20 E.

## What it shows

| ArmaTAK sends | The map draws |
| --- | --- |
| Own position on the GNSS port (CoT, or NMEA when EUD type is WinTAK) | Blue dot with red ring and heading |
| Team members `a-f-G-U-C-I`, vehicles, aircraft, UAVs | 2525-style frames (friendly/hostile/neutral/unknown) with infantry, armour, APC, helicopter, fixed-wing, UAV glyphs, heading and callsign |
| Map markers `b-m-p-s-m`, `a-h-G`, `a-f-G` | Spot markers and contacts |
| Ellipses `u-d-c-e`, rectangles `u-d-r`, lines `u-d-f`, routes `b-m-r` | Shapes in the sender's colours |
| Deletes `t-x-d-d` | Removes the item |

Units and users disappear at their stale time (measured from when they arrive, so a clock difference between
PCs doesn't matter). Marks (markers, shapes, routes, graphics, 9-lines) never go stale: they stay until deleted
(v0.9.23). Units and users not updated for 60 s are drawn faded; marks never are.

Click a symbol for details (MGRS, lat/lon, height, ground elevation, course and speed, range and
bearing from you). The status bar shows the cursor's MGRS, lat/lon, elevation and range/bearing.

## Layout and controls

The layout follows ATAK. The map fills the window, and the side panel slides over its right side.
Everything, the panel included, is drawn by the one map control: Field Tablet showed the map but
not panels built from ordinary Windows buttons.

- **Top right:** a row of tool icons. The **≡** button at the far right opens the side menu.
- **Side menu:** shows every tool. Tools that aren't on the top bar are always here.
  **Edit top bar…** (or Settings → Choose top-bar tools) lets you tap tools onto or off the top bar.
  The choice is saved.
- **Tools:** Maps (online sources, imagery, elevation), Contacts, Labels, Trails, Elevation,
  Data packages, Show all, Network (ports and packet counts), Settings, Field Tablet, Clear contacts and
  Pan buttons.
- **Left side:** north indicator, **locate** (follow me; tap again to stop), zoom **+ / −**, and
  an optional pan pad. The tablet overlay may not pass mouse drags through to a hosted Windows
  app while Arma has focus, so the pan pad is on by default.
- **Bottom left:** grid reference and elevation under the cursor (or the map centre), and a scale
  bar.
- **Bottom right:** your own callsign, grid reference, height and speed. "NO GPS" means ArmaTAK
  hasn't sent your position for 10 seconds.
- **Details:** tap a contact to open its details in the side panel.

Keyboard: drag or arrow keys pan, wheel or +/- zoom, double-click zooms in, **F7** centres on you,
**Esc** closes the details.

## Data packages

The **Data packages** tool (download-tray icon) imports these:
- ATAK data packages (`.zip`, with or without `MANIFEST/manifest.xml`)
- KML and KMZ overlays
- loose `.cot` files

You can also drag files onto the map.

- **CoT in the package:** markers, contacts, routes, circles, rectangles and freehand drawings
  are drawn the same way as live ArmaTAK traffic.
- **KML:** placemarks become markers, lines and filled polygons in their KML colours.
- **Map sources:** `customMapSource` XMLs inside a package are added to the Maps page.
- **Not used:** attachments such as photos are listed as skipped.

Imported items don't go stale. A copy of each package is kept in
`%LOCALAPPDATA%\TABTAK\datapackages`, so the items come back when the app restarts.
The Data packages page lists what's on the map. **Show** zooms to a package and **Remove**
takes it off. **Clear contacts** only clears live traffic.

## Basemap imagery and elevation

**MBTiles:** Maps → Open MBTiles file… (or `Imagery=C:\path\file.mbtiles` in settings.ini). PNG or
JPG tiles, plain `tiles` table or the deduplicated `map` + `images` layout; rows are TMS as the spec
says. Vector (pbf) MBTiles are refused. Read directly from the SQLite file by a built-in reader.

Everything is on the **Maps** tool page.

**Online map sources (ATAK `customMapSource` XML).** The same XML files ATAK and WinTAK use, for
example:

```xml
<customMapSource>
    <name>Salkhad Satellite</name>
    <minZoom>10</minZoom>
    <maxZoom>19</maxZoom>
    <tileType>jpg</tileType>
    <url>https://tiles.example.com/Salkhad_Sat/{$z}/{$x}/{$y}.jpg</url>
</customMapSource>
```

**Maps → Add online map source (XML)…** copies the files into
`%LOCALAPPDATA%\TABTAK\mapsources`, and they appear on the Maps page from then on.
XMLs in a `mapsources` folder next to the EXE are listed too, so the Salkhad Satellite and Topo
sources ship that way. The URL can use `{$z} {$x} {$y}`, `{$q}` (Bing quadkey) and
`{$serverpart}` with `<serverParts>`. `<invertYCoordinate>true</invertYCoordinate>` handles TMS
servers. Tiles download in the background, centre of the view first. They're kept in
`%LOCALAPPDATA%\TABTAK\tilecache`, so an area you have viewed once still works offline.
Past `maxZoom` the deepest tiles are enlarged. The status bar shows the tile count and any
download errors.

**DCS Syria maps (v0.9.10).** `mapsources` also ships four maps made from DCS World's Syria
terrain (Eagle Dynamics-authorised DCS/Arma sync trial): `DCS_Syria_Sat`, `DCS_Syria_Map` (F10
charts), `Salkhad_SatDCS` and `Salkhad_TopoDCS` (Salkhad's Arma map with DCS imagery around it).
They are served from `https://tiles.clearedhot.ca:8448/armatak-dcs/` only to clients presenting
the TABTAK client certificate, which is built into the EXE (`src/Resources/tabtak-client.p12`)
and offered on any https request whose server asks for a certificate. A `tabtak-client.p12`
(password `tabtak`) next to TABTAK.exe replaces it. **Maps → Advanced settings** shows the
certificate in use. Keep these maps off public servers and catalogs.

**Maps → Open georeferenced image…** opens a single image:
- GeoTIFF in EPSG:4326 (degrees) or EPSG:3857 (Web Mercator metres), or
- PNG/JPG/TIF with a world file beside it (`.pgw`, `.jgw`, `.tfw`, `.wld`), or
- an image with a `<image>.bounds` text file: `north=`, `south=`, `east=`, `west=` in degrees.

Large imagery (more than about 8000 px a side) should be a tile folder instead:
**Maps → Open tile folder…** opens `{z}/{x}/{y}.png|jpg` tiles (XYZ). Older `gdal2tiles` output is TMS and is
detected by its `tilemapresource.xml`; set `ImageryTms=true|false` in settings to force it.
`gdal2tiles.py --xyz -z 10-17 imagery.tif tiles` makes a suitable folder.

**Elevation** opens a GeoTIFF (uncompressed, LZW or Deflate; 8/16/32-bit integer or 32-bit float)
or an ESRI ASCII grid (`.asc`). With no imagery it is drawn as tinted shaded relief; over imagery it
adds hill shading. Elevation under the cursor shows in the status bar.

Imagery and elevation must be in the same real-world coordinates ArmaTAK uses for the terrain
(for Altis, ArmaTAK places the island at its calibrated location in the Aegean).

## Chat

The Chat tool lists All Chat Rooms and your conversations; a player's details page has
**Message …**. TABTAK sends chat to ArmaTAK's *TAK chat input port* (Settings → *Chat and markers
go to*, default 17013). ArmaTAK passes it to the other players' ArmaTAK as a hidden game event and
each sends it to that player's tablet or TAK device. All Chat Rooms reaches your side; a private
chat reaches only that player. Everyone needs ArmaTAK's **Player chat** setting on (the default) and a
connected tablet or TAK device. `Chat=false` in settings.ini hides chat.

## TAK Server

Menu > **TAK Server** connects TABTAK to a TAK Server. When the Arma server hands out TAK accounts
(ArmaTAK server setting "Hand out TAK accounts by side"), TABTAK gets the account for your side, or the
Zeus account in a Zeus slot, from ArmaTAK and connects by itself; it switches when your slot changes.
Otherwise type the server, ports (streaming 8089, enrollment 8446), username and password and press
**Connect**. TABTAK enrolls for a client certificate with them (like ATAK's "Enroll for client
certificate"), keeps it in `%LOCALAPPDATA%\TABTAK\takserver`, and streams CoT over TLS.
On the TAK Server it subscribes to every Data Sync mission the account can see (port 8443, with the same
certificate) and draws their contents; markers and shapes made on the tablet go into the side's mission
(the one named for the side, or the only one).

While connected, your position, markers, drawings and chat go to the TAK Server, which shares them with
Arma (ArmaTAK's TAK Server sync) and everyone else; what the server sends is drawn on the map. Without a
connection everything goes to ArmaTAK as before. `TakServer=false` in settings.ini turns the link off.

## Markers on the Arma map

Tap **Drop marker**, then tap the map. The marker goes to ArmaTAK's *TAK chat input port* (Addon
Options > ArmaTAK, default 17013, UDP) and ArmaTAK draws it on the Arma map for you, your group or
your side (setting *TAK markers on the Arma map*, which must not be Off). Its details page renames,
recolours, retypes (spot, enemy, friendly, waypoint), moves or deletes it on both maps. Markers are
saved in `%LOCALAPPDATA%\TABTAK\mymarkers.cot`. Settings → *Markers go to* changes the port.

## Settings

Saved to `%LOCALAPPDATA%\TABTAK\settings.ini`. A `settings.ini` next to the EXE is used
instead when present (handy for shipping it inside a mod folder). See `settings.example.ini`.
Command line: `--self-port N --team-port N --imagery PATH --elevation PATH --register`.

Only one copy runs at a time (it owns the UDP ports); launching it again brings the first window
forward. If a port is taken (for example WinTAK on 4242), the status bar says so in orange. Change
the port under **Settings** and in ArmaTAK's dialog.

## Build

    cd src && dotnet build -c Release     # works on Windows or Linux (.NET 8 SDK)
    cd tests && dotnet run -- data        # parser, MGRS, UDP, GeoTIFF/ASC tests

### Release check (run before every release)

    tools/release-check.sh 0.5 out/       # Linux: needs mono, xvfb and the .NET 8 SDK
    powershell -ExecutionPolicy Bypass -File tools\release-check.ps1 0.5 out -ArmaTak C:\path\to\armatak-private   # Windows

On Windows the same script runs in Git Bash: the feature checks run natively on .NET Framework 4.8 in a real
window, with `TABTAK_LOCALAPPDATA` pointing the app at a scratch folder so a run never touches your settings,
markers or Rabbit Field Tablet entry. The `.ps1` uses the repo's `.dotnet` SDK when PATH has no .NET 8 SDK.

It builds everything, checks the version numbers agree, runs the unit tests, then runs
`tests/ReleaseCheck` against the real app window: it feeds CoT and NMEA over UDP, taps every
top-bar icon, menu tile and panel button, edits the top bar, opens contacts and details, loads
online tiles from a customMapSource XML (local server), imagery, a tile folder, elevation and a
data package, changes ports, registers with Field Tablet, checks labels never overlap and the map
fills the window at several sizes, and captures every page through WM_PRINT. It also enforces the
tablet rule: the window holds one control and nothing is drawn in child windows. The report
(`release-check-<version>.md`) lists every result and what the gate cannot check.

Set `ARMATAK_REPO` to the ArmaTAK source (default `../armatak-private`) and install `rustc`, and
the gate also compiles ArmaTAK's own `parse_geochat` and `parse_tak_marker` and runs them on every
marker and chat message the app sent, so a format ArmaTAK would ignore fails the release.

### User guide

The release check saves the guide's screenshots in `<out>/feature-check/guide/`:

    node tools/guide/build.js out/feature-check/guide 0.7 TABTAK-0.7-Guide.pdf tools/guide/changes-0.7.html tools/guide/chat-0.7.html
