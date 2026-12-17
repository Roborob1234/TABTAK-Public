# TABTAK Plugin SDK 1.0

Build your own additions to TABTAK's screen, the way ATAK plugins add to ATAK: menu tiles, side-panel pages, map layers, right-click entries and buttons on a marker's details page. You don't need TABTAK's source. The SDK is free under the MIT licence (see `LICENSE`); TABTAK itself stays closed.

A TABTAK plugin is a small separate program. TABTAK starts it, talks to it over a private local connection, and draws everything it asks for inside TABTAK's own window, so it works on the Rabbit Field Tablet too.

## What's here

| Path | What |
|---|---|
| `TABTAK-Plugin-SDK-Guide.pdf` | the guide: how plugins work, step by step, with pictures |
| `PROTOCOL.md` | the full message reference (for other languages) |
| `csharp/` | `TABTAK.PluginSdk.dll` (.NET Standard 2.0, so .NET Framework 4.6.1+ or .NET 6+) and its source |
| `python/tabtak_plugin.py` | the Python 3.8+ module (one file, no other packages) |
| `examples/range-rings-cs/` | the Range rings example in C# |
| `examples/range-rings-py/` | the same example in Python |

## Quick start (Python)

1. Make a folder `Plugins\hello` beside `TABTAK.exe`.
2. Copy `tabtak_plugin.py` into it, and add `plugin.json`:
   ```json
   {"id": "hello", "name": "Hello", "version": "1.0", "run": "main.py", "api": 1, "permissions": []}
   ```
3. Add `main.py`:
   ```python
   import tabtak_plugin as tak
   p = tak.connect()
   p.add_tile("hello", "Hello")
   p.set_page("main", "Hello", tak.Page().heading("Hi").button("go", "Press me", accent=True))
   @p.on("tile")
   def tile(msg): p.open_page("main")
   @p.on("click")
   def click(msg): p.banner("Pressed " + msg["id"])
   p.run()
   ```
4. In TABTAK: **Settings > Plugins > Reload plugins**, tap **Hello**, then **Turn on**. Its tile is now in the ≡ menu.

## Quick start (C#)

Reference `TABTAK.PluginSdk.dll`, build an .exe, and put it with its `plugin.json` in a folder under `Plugins`:

```csharp
using Tabtak.PluginSdk;
using (var tak = Plugin.Connect())
{
    tak.AddTile("hello", "Hello");
    tak.SetPage("main", "Hello", new Page().Heading("Hi").Button("go", "Press me", accent: true));
    tak.TileTapped += id => tak.OpenPage("main");
    tak.Clicked += (page, id) => tak.Banner("Pressed " + id);
    tak.Run();
}
```

## Rules a plugin lives by

* Players turn each plugin on themselves, after seeing what it asks to do. A changed file turns it off again (set `PluginDevMode=true` in `settings.ini` while you develop).
* Ask only for the permissions you need: `position`, `contacts`, `chat.read`, `chat.send`, `cot.send`, `map`.
* A plugin never gets TABTAK's TAK Server login, certificates or settings, can't send as the player, and can't change or delete markers it didn't send.
* Keep the data you need in `TABTAK_PLUGIN_DATA`.
