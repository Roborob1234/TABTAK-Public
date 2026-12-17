# TABTAK plugin protocol, API 1

This is the full contract between TABTAK (0.9.28 and later) and a plugin. The C# library and the Python module in this SDK implement it; you only need this page to write a plugin in another language.

## The plugin folder

A plugin is one folder under `Plugins\` beside `TABTAK.exe` (or under the folder set by `PluginFolder=` in `settings.ini`). It holds a `plugin.json`:

```json
{
  "id": "range-rings",
  "name": "Range rings",
  "version": "1.0.0",
  "author": "C SQN 075",
  "description": "Draws range rings around you or any point.",
  "run": "RangeRings.exe",
  "args": "",
  "api": 1,
  "permissions": ["position", "cot.send"]
}
```

* `id`: 2 to 64 characters, lower-case letters, digits, `.`, `_` and `-`, starting with a letter or digit. It must be unique.
* `run`: a file inside the folder (no `..`, no absolute path): `.exe`, `.cmd`, `.bat`, `.py` or `.pyw`. Python files run with `py -3` on Windows (`python3` elsewhere), or with `PluginPython=` from `settings.ini`.
* `api`: must be 1.
* `permissions`: any of the ones below. A plugin with an unknown permission can't be used.
* `args` (optional): a command-line string passed to the program.

| Permission | Lets the plugin |
|---|---|
| `position` | receive `self` (your callsign, uid and position) and get `self_uid` in `welcome` |
| `contacts` | subscribe to everything on the map (`contact`, `contact.removed`) |
| `chat.read` | receive incoming chat |
| `chat.send` | send chat as you |
| `cot.send` | put markers on the map and send them to ArmaTAK / the TAK Server |
| `map` | move the map (`map.goto`) |

Adding tiles, pages, layers, right-click entries, details buttons, banners and log lines needs no permission.

## Trust

* Every plugin is **off** until the player turns it on in **Settings > Plugins**. That page shows what the plugin asks to do.
* Turning a plugin on approves its files as they are: TABTAK takes a SHA-256 fingerprint of every file in the folder (`__pycache__` and `*.pyc` left out). If any file changes, the plugin is off again until the player turns it on again. Set `PluginDevMode=true` while you develop so it stays on across rebuilds.
* A unit can set `PluginsApprovedOnly=true` and list the allowed fingerprints in `plugins-approved.txt` beside `TABTAK.exe`, one per line (the 64-character fingerprint first, then anything you like, such as the name). The fingerprint is shown on each plugin's page.
* A plugin never gets TABTAK's TAK Server login, certificates or settings. It runs as the same Windows user as TABTAK, so it is a program like any other: only run plugins from people you trust.

## Starting and connecting

TABTAK starts the `run` file hidden, in the plugin folder, with these environment variables:

| Variable | Meaning |
|---|---|
| `TABTAK_PLUGIN_PORT` | TCP port on 127.0.0.1 to connect to |
| `TABTAK_PLUGIN_KEY` | one-time key for this start |
| `TABTAK_PLUGIN_ID` | the plugin's id |
| `TABTAK_PLUGIN_DATA` | a folder the plugin may keep files in (`%LOCALAPPDATA%\TABTAK\plugins\<id>`) |

Connect within 5 seconds and send `hello`. Each message is one JSON object on one line (UTF-8, ending `\n`, at most 1 MB). Every message has a `type`.

```json
{"type":"hello","key":"<TABTAK_PLUGIN_KEY>","api":1}
```

TABTAK answers:

```json
{"type":"welcome","tabtak":"0.9.28","api":1,"permissions":["position","cot.send"],"data_dir":"...","callsign":"ROB","self_uid":"...","world":"Salkhad"}
```

`self_uid` and `world` are only there with `position`. A wrong key closes the connection. Standard output and error are kept as the plugin's recent messages on its page.

When TABTAK closes, or the player turns the plugin off, it sends `{"type":"shutdown"}`, waits 0.8 s and then ends the process. A plugin that ran for over 20 s and then dies is started again, at most 3 times.

Limits: 400 messages a second; 4 tiles, 32 pages (300 items each), 16 layers (5000 items in all), 8 right-click entries and 8 details buttons per plugin; 2000 markers sent.

When TABTAK refuses a request it replies `{"type":"error","for":"<type>","text":"<why>","req":<your req>}` and notes it on the plugin's page. Any request may carry a `req` value, which is echoed back.

## Plugin to TABTAK

| type | fields | notes |
|---|---|---|
| `log` | `text` | a line on the plugin's page |
| `subscribe` | `contacts` (bool), `types` (list of CoT type prefixes) | needs `contacts` |
| `tile.add` | `id`, `name`, `glyph` or `icon` | a tile in the ≡ menu; `icon` is a PNG file in the plugin folder |
| `tile.remove` | `id` | |
| `page.set` | `page`, `title`, `items` | creates or replaces a page (see Page items) |
| `page.open` | `page` | shows it in the side panel |
| `page.close` | | closes the panel if it shows one of this plugin's pages |
| `layer.set` | `layer`, `name`, `visible`, `items` | replaces the layer |
| `layer.update` | `layer`, `items`, `remove` (ids) | adds or replaces items by id |
| `layer.remove` | `layer` | |
| `context.add` | `id`, `label`, `target` (`contact`, `map` or `any`), `types` (CoT type prefix) | an entry in the map's right-click menu |
| `context.remove` | `id` | |
| `details.add` | `id`, `label`, `types` | a button on a marker's details page |
| `details.remove` | `id` | |
| `banner` | `text`, `seconds` (2 to 30) | a message across the top of the map |
| `map.goto` | `lat`, `lon`, `zoom` (optional) | needs `map` |
| `chat.send` | `text`, `to` (optional, default All Chat Rooms) | needs `chat.send` |
| `cot.send` | `marker` {`uid`, `type`, `lat`, `lon`, `hae`, `callsign`, `remarks`, `color`} or `xml` | needs `cot.send`; TABTAK replies `{"type":"sent","uid":...}` |
| `cot.delete` | `uid` | only for markers this plugin sent |

`cot.send` is refused for your own uid, for a uid already on the map that the plugin didn't send, and for types starting `y-`, `t-x-` or `b-t-f` (ArmaTAK control messages and chat).

### Map items

`{"id":"a","kind":"circle","lat":32.4,"lon":36.7,"radius":500,"color":"#ffd040","width":2,"dashed":true,"label":"500 m"}`

| field | for |
|---|---|
| `kind` | `point`, `line`, `area`, `circle` or `text` |
| `lat`, `lon` | position (point, circle, text) |
| `points` | `[[lat,lon],...]` for line and area |
| `radius` | metres, for circle |
| `sidc` / `icon` / `glyph` | a point's look: a 2525C SIDC, a PNG in the plugin folder, or a TABTAK glyph name |
| `color`, `fill` | `#rrggbb` or `#aarrggbb` |
| `width`, `size`, `dashed`, `label` | line width (0.5 to 12), point size (6 to 96 px), dashes, a label |

A tap on a point sends `item`.

### Page items

| type | fields | event |
|---|---|---|
| `heading` | `text` | |
| `text` | `text`, `color`, `size` (9 to 22) | |
| `button` | `id`, `text`, `accent`, `half` | `click` {page, id} |
| `check` | `id`, `text`, `value` | `check` {page, id, value} |
| `field` | `id`, `value`, `label`, `numeric`, `password` | `field` {page, id, value, enter} |
| `keys` | `columns`, `height`, `keys` [{`id`,`text`,`sub`,`on`,`dim`}] | `click` {page, id} |
| `table` | `id`, `columns`, `weights`, `rows` [{`id`,`cells`,`color`}], `empty` | `row` {page, id, row} |
| `display` | `lines`, `tx` | a radio-style text display |

## TABTAK to plugin

| type | fields | when |
|---|---|---|
| `welcome` | see above | after `hello` |
| `self` | `uid`, `callsign`, `lat`, `lon`, `hae`, `course`, `speed`, `world` | your position changed (needs `position`; at most once a second) |
| `view` | `lat`, `lon`, `zoom` | the map moved |
| `contact` | `uid`, `cot_type`, `how`, `callsign`, `lat`, `lon`, `hae`, `course`, `speed`, `remarks`, `sidc`, `group`, `role`, `drawing`, `live`, `mine`, `self` | something on the map changed (after `subscribe`) |
| `contact.removed` | `uid` | |
| `chat` | `conversation`, `from`, `text`, `time` | needs `chat.read` |
| `tile` | `id` | the tile was tapped |
| `click`, `check`, `field`, `row` | see Page items | |
| `context` | `id`, `uid` (absent on an empty spot), `lat`, `lon`, `callsign` | a right-click entry was chosen |
| `details` | `id`, `uid`, `lat`, `lon`, `callsign` | a details button was tapped |
| `item` | `layer`, `id` | a layer point was tapped |
| `sent` | `uid`, `req` | after `cot.send` |
| `error` | `for`, `text`, `req` | a request was refused |
| `shutdown` | | stop now |

New fields may be added in later TABTAK versions; ignore fields you don't know.
