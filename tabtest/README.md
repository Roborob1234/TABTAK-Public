# TABTEST v0.1.3 (in the TABTAK repository, folder tabtest/)

A small Windows tool that plays a looping script of Cursor-on-Target (CoT) messages at **TABTAK**,
so you can test TABTAK without running Arma. It sends what ArmaTAK 1.1.1 sends: plain CoT XML over
UDP to your own position port (4349) and the team/markers port (4242).

- Windows 10/11, .NET Framework 4.8 (already part of Windows). One EXE, no installer, normal user level.
- `TABTEST-<version>-Guide.pdf` explains every button and the script format, with screenshots.

## Quick start

1. Unzip anywhere and run `TABTEST.exe`. Start TABTAK on the same PC.
2. Leave Target address `127.0.0.1`, Own position port `4349`, CoT port `4242` (TABTAK's defaults).
3. Pick a scenario, for example **Salkhad patrol**, and click **Start**. Your position, the team,
   vehicles, aircraft, markers and drawings appear on TABTAK around Salkhad (32.49 N 36.71 E).
4. **Stop** stops sending. **Delete all from map** sends a delete for everything this run put on
   TABTAK's map.

Arma with ArmaTAK sends to the same ports, so close Arma (or disconnect ArmaTAK's EUD) while you test.

## Window

| Control | What it does |
| --- | --- |
| Target address | Where to send. `127.0.0.1` is this PC. Another PC's address tests TABTAK over the network. |
| Own position port | ArmaTAK's "Network GNSS Port" (4349). The script's `self` line goes here. |
| CoT port | ArmaTAK's "CoT Port" (4242): team, vehicles, aircraft, markers, drawings, deletes. |
| Own position as NMEA | Sends `self` as NMEA (GPRMC + GPGGA), as ArmaTAK does when its EUD type is WinTAK. |
| Listen on port 17013 | Acts as ArmaTAK's TAK chat input: markers you drop on TABTAK (and chat, when it's on) show in the log. |
| Scenario | Built-in scripts, then `.txt` files in the `scenarios` folder beside the EXE, then files you opened. |
| Open file... / Edit / View / Save copy... / Reload / Folder | Open a script, edit it in Notepad (built-ins open read-only: View), copy one to edit, re-read after editing, open the scenarios folder. |
| Loops | How many times to play the script. 0 plays until Stop. |
| Speed x | Plays the script's timeline faster (2 = twice as fast) or slower (0.5). |
| Unit updates/s | How often moving contacts report (ArmaTAK's own rate is about 1/s). |
| Check script | Reads the script and lists errors and warnings with line numbers. |
| Stress | Adds extra moving contacts, each reporting N times a second, to load TABTAK. They are deleted when you Stop. |
| Log every message / Show XML | Shows each message sent (and its XML) in the log. |
| Clear log / Save log... | Empties the log or saves it to a text file. Ctrl+C copies selected lines. |

Settings are saved in `%LOCALAPPDATA%\TABTEST\tabtest.ini`.

## Built-in scenarios

| Scenario | Tests |
| --- | --- |
| Salkhad patrol | Everything together: own position, a section on a route, a vehicle, a helicopter and a UAV orbiting, enemy markers that appear, move and are deleted, an AO, a phase line, an objective ellipse, a polygon, one chat line. 3 minutes a loop. |
| Markers and drawings | Each marker type and affiliation, ellipse, circle, rectangle, line, closed shape, colours; moves; then deletes them one by one. |
| Air ops | Helicopters, a jet, UAVs and a convoy at speed; an enemy helicopter that comes and goes. The jet and a UAV lase targets, sending laser spots (SPIs) like ArmaTAK: a fixed point, a marker, and the moving enemy helicopter. Try 4 updates/s. |
| Stale and dropouts | A unit that goes quiet (faded, then stale), own position dropping out (NO GPS) and coming back, a marker with a 45 s stale that TABTAK keeps (from TABTAK 0.9.23 marks never go stale). |
| Basic | Own position and one team member. |

## Writing a scenario

A scenario is a text file. Save a copy of a built-in and change it. One instruction per line;
`#` starts a comment; `##` lines at the top are the description shown in the window.
Positions are `lat,lon` (e.g. `32.4917,36.7111`) or `@east,north` in metres from the origin
(e.g. `@300,-150` is 300 m east, 150 m south). No spaces inside a position.

```
name     My test
origin   32.4917 36.7111     # centre for @ positions
length   120                 # seconds per loop
stale    30                  # unit reports go stale after (s)
markerstale 600              # markers and drawings go stale after (s)
refresh  15                  # re-send markers and drawings every (s); 0 = never
clear    yes                 # delete markers and drawings at the end of each loop
rate     1                   # default unit updates per second
hae      1300                # default height (m)

# Moving contacts, reported every update. self = own position (GNSS port).
self  ME   "Alpha 1-1" a-f-G-U-C-I  speed=1.5 route @0,0 @300,0 @300,200
unit  A12  "Alpha 1-2" a-f-G-U-C-I  group=Cyan role="Team Lead" speed=1.5 @0,20 @300,20 mode=loop
unit  H1   "Hawk 1"    a-f-A-M-H    speed=45 hae=1500 radius=1500 orbit @0,0
unit  V1   "Bravo 1"   a-f-G-E-V-A-A speed=8 @-500,0 @500,0 from=30 until=90

# Timed steps: at <seconds into the loop> <action> ...
at 5   marker   EN1  "Enemy MG"  a-h-G  @400,250  remarks="dug in" color=red
at 30  move     EN1  @450,260
at 60  delete   EN1
at 5   ellipse  OBJ  "OBJ Gold"  @500,300 major=300 minor=150 angle=45 color=red fill=#40FF0000
at 5   circle   C1   "Circle"    @0,-300 radius=150
at 5   rect     AO   "AO"        @-1000,1000 @2000,-1000 color=green
at 5   line     PL   "PL Blue"   @800,-800 @800,800 color=blue
at 5   polygon  SBF  "SBF"       @100,100 @200,100 @200,200 color=cyan
at 20  chat     "Alpha 1-2" "Contact front"
at 25  log      "Phase 2"
at 26  laser    H1   EN1                 # H1's laser spot (SPI) on EN1; also a position, or a unit uid
at 40  laser    H1   off
at 30  raw port=4242 <event version="2.0" uid="X1" type="a-n-G" how="h-e" time="{now}" start="{now}" stale="{stale+300}"><point {@100,100} hae="0" ce="9999999" le="9999999"/><detail><contact callsign="Raw"/></detail></event>
```

- **Unit options:** `speed=` m/s; positions after it are a route (`mode=pingpong` back and
  forth, default; `mode=loop` restart at the first point; `mode=once` stop at the end); `radius=`
  orbits the first position; `hae=` height; `group=` and `role=` (ATAK team colour and role);
  `stale=`; `remarks=`; `port=` (`gnss`, `cot` or a number); `from=`/`until=` or
  `active=0-40;60-120` to report only in those seconds.
- **Marker types:** `b-m-p-s-m` spot marker; `a-f-G`, `a-h-G`, `a-n-G`, `a-u-G` friendly, hostile,
  neutral, unknown, and longer types such as `a-h-G-E-V-A-T` (hostile armour).
- **Colours:** `red green blue yellow cyan magenta white black orange purple brown grey`, or
  `#RRGGBB` / `#AARRGGBB` (AA = opacity, `40` is about 25%).
- **Drawings** become `u-d-c-e` (ellipse, circle), `u-d-r` (rect: 2 opposite corners or 4 corners)
  and `u-d-f` (line; polygon closes itself). `delete` sends `t-x-d-d`.
- **laser** sends the unit's laser spot (SPI) with every update until `off`, as ArmaTAK does
  when an aircraft's laser designator is on: type `b-m-p-s-p-i`, uid `<unit uid>.SPI1`, callsign
  `<callsign>.DP1`, linked to the unit, 7 s stale. `off` sends no delete; the spot goes stale.
  The target is a position, a marker uid (follows its moves) or a unit uid (follows it).
- **raw** sends the rest of the line as it is. `{now}`, `{stale}` (now + 60 s), `{stale+N}`,
  `{lat}`, `{lon}` and `{@e,n}` (gives `lat="…" lon="…"`) are filled in.

## Build

Source in `TABTEST-<version>-source.zip`. `dotnet build src -c Release` (needs the .NET SDK; targets
.NET Framework 4.8). `tools/release-check.sh <version> <out>` runs the release gate: scenario and
protocol checks through TABTAK's own parser and track store (`TABTAK_SRC`), and the real window under
Mono + Xvfb.
