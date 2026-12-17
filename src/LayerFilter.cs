using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.31 (Rob, feature report item 4): the layer filter. With marks that never go stale (0.9.23), Arma map
    /// markers, AI units, drawings, Data Sync items, plugin layers and other mods' markers, the map fills up fast in a
    /// full session. One page of switches hides whole kinds of map content; what is hidden is remembered in
    /// settings.ini (HiddenLayers=), and a pill on the map says how much is hidden so nobody is lost behind a
    /// forgotten filter.
    ///
    /// Every item on the map has exactly one kind (players, AI units, my marks, others' markers, drawings, Arma map
    /// markers, other mods' markers, SPIs) and, when it has one, a side (friendly, hostile, neutral, unknown, from its
    /// CoT type or 2525C symbol). It is drawn only when both its kind and its side are shown. You yourself are always
    /// drawn, and so is whatever is selected (opening a contact from a list still shows it).
    /// </summary>
    public static class LayerFilter
    {
        public class Layer
        {
            public string Id, Name, Group;
            public Layer(string id, string name, string group) { Id = id; Name = name; Group = group; }
        }

        public const string SideGroup = "Sides", KindGroup = "What", OverlayGroup = "On the map";

        /// <summary>The built-in switches, in the order the page shows them.</summary>
        public static readonly Layer[] Builtin =
        {
            new Layer("friendly", "Friendly", SideGroup),
            new Layer("hostile", "Hostile", SideGroup),
            new Layer("neutral", "Neutral", SideGroup),
            new Layer("unknown", "Unknown", SideGroup),
            new Layer("players", "Players (ATAK, WinTAK, tablets)", KindGroup),
            new Layer("units", "AI units and vehicles", KindGroup),
            new Layer("mine", "My markers and drawings", KindGroup),
            new Layer("markers", "Others' markers and 9-lines", KindGroup),
            new Layer("drawings", "Others' drawings and tactical graphics", KindGroup),
            new Layer("arma", "Arma map markers", KindGroup),
            new Layer("api", "Other mods' markers", KindGroup),
            new Layer("spi", "SPIs (laser spots)", KindGroup),
            new Layer("trails", "Trails", OverlayGroup),
            new Layer("labels", "Labels", OverlayGroup),
        };

        /// <summary>Hidden layer ids (built-in ids, "api:&lt;tag&gt;", "plugin:&lt;plugin&gt;/&lt;layer&gt;"). Labels and
        /// trails are kept in MapView.ShowLabels/ShowTrails (their own settings), not here.</summary>
        public static readonly HashSet<string> Hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Bumped on every change, so the map knows to count again.</summary>
        public static int Version { get; private set; }

        public static bool IsHidden(string id) => Hidden.Contains(id);

        public static void Set(string id, bool shown)
        {
            if (string.IsNullOrEmpty(id)) return;
            bool changed = shown ? Hidden.Remove(id) : Hidden.Add(id);
            if (changed) Version++;
        }

        public static void ShowAll() { if (Hidden.Count > 0) { Hidden.Clear(); Version++; } }

        /// <summary>Reads HiddenLayers= (comma separated ids). Anything not a plain id is dropped.</summary>
        public static void Load(string list)
        {
            Hidden.Clear();
            foreach (var raw in (list ?? "").Split(','))
            {
                string id = raw.Trim();
                if (id.Length == 0 || id.Length > 140 || id == "trails" || id == "labels") continue;
                bool ok = true;
                foreach (char c in id) if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' || c == ':' || c == '/')) { ok = false; break; }
                if (ok) Hidden.Add(id.ToLowerInvariant());
            }
            Version++;
        }

        public static string Save() => string.Join(",", Hidden.OrderBy(x => x, StringComparer.Ordinal));

        /// <summary>
        /// The side an item is on, from a CoT atom (a-f, a-h ...) or else its 2525C symbol: "friendly", "hostile",
        /// "neutral", "unknown", or null for items with no side (plain markers, drawings without a symbol).
        /// </summary>
        public static string SideOf(CotEvent e)
        {
            char a = e.Affiliation;
            if (a == '\0' && !string.IsNullOrEmpty(e.Sidc) && e.Sidc.Length > 1) a = char.ToLowerInvariant(e.Sidc[1]);
            else if (a == '\0') return null;
            switch (a)
            {
                case 'f': case 'a': case 'd': case 'm': return "friendly";
                case 'h': case 's': case 'j': case 'k': return "hostile";
                case 'n': case 'l': return "neutral";
                case 'u': case 'p': case 'o': case 'g': case 'w': case 'x': return "unknown";
                default: return null;
            }
        }

        /// <summary>The kind of map item: players, units, mine, markers, drawings, arma, api, spi.</summary>
        public static string KindOf(Track t, string ownPackage)
        {
            var e = t.Event;
            if (e.IsSpi || e.Type.StartsWith("b-m-p-s-p-loc")) return "spi";
            if (ownPackage != null && t.Package == ownPackage) return "mine";
            if (!string.IsNullOrEmpty(e.ApiSource)) return "api";
            if (e.IsLive) return string.IsNullOrEmpty(e.Endpoint) ? "units" : "players";
            if (!string.IsNullOrEmpty(e.ArmaMarker) || (e.IconsetPath ?? "").StartsWith(ArmaIcons.IconsetUid + "/", StringComparison.OrdinalIgnoreCase)) return "arma";
            if (e.IsDrawing || (!string.IsNullOrEmpty(e.Sidc) && e.Sidc[0] == 'G')) return "drawings";
            return "markers";
        }

        /// <summary>Whether an item is drawn, given what is hidden. Self and the selected item always are.</summary>
        public static bool Shown(Track t, string selfUid, string selectedUid, string ownPackage)
        {
            if (Hidden.Count == 0) return true;
            var e = t.Event;
            if (e.Uid == selfUid || (selectedUid != null && e.Uid == selectedUid)) return true;
            string kind = KindOf(t, ownPackage);
            if (Hidden.Contains(kind)) return false;
            if (kind == "api" && Hidden.Contains("api:" + e.ApiSource)) return false;
            string side = SideOf(e);
            return side == null || !Hidden.Contains(side);
        }

        /// <summary>How many items each switch covers right now (kinds, sides and "api:&lt;tag&gt;").</summary>
        public static Dictionary<string, int> Count(IEnumerable<Track> tracks, string selfUid, string ownPackage)
        {
            var n = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            void Add(string k) { if (k != null) n[k] = (n.TryGetValue(k, out int v) ? v : 0) + 1; }
            foreach (var t in tracks)
            {
                if (t.Event.Uid == selfUid || !MapView.Drawable(t.Event)) continue;
                string kind = KindOf(t, ownPackage);
                Add(kind);
                if (kind == "api") Add("api:" + t.Event.ApiSource);
                Add(SideOf(t.Event));
            }
            return n;
        }
    }

    /// <summary>A switch on the layer filter page: a check box that acts at once.</summary>
    public class SwitchItem : CheckItem
    {
        public Action<bool> Changed;
        public override Action Click(Point pt, SidePanel p) => () => { Value = !Value; Changed?.Invoke(Value); };
    }

    public partial class MainForm
    {
        /// <summary>Hidden plugin layers are kept here too ("plugin:&lt;plugin id&gt;/&lt;layer id&gt;").</summary>
        internal static string PluginLayerKey(string pluginId, string layerId) => ("plugin:" + pluginId + "/" + layerId).ToLowerInvariant();

        void ApplyLayerFilter()
        {
            _settings.HiddenLayers = LayerFilter.Save();
            _settings.Labels = _map.ShowLabels; _settings.Trails = _map.ShowTrails;
            _settings.Save();
            _dirty = true;
            _map.Invalidate();
        }

        void BuildLayerFilterPage()
        {
            Side.Title = "Layer filter";
            var tracks = _store.Snapshot();
            var count = LayerFilter.Count(tracks, _store.SelfUid, _store.OwnPackage);
            int hidden = _map.CountHidden();
            bool anyOff = LayerFilter.Hidden.Count > 0 || !_map.ShowLabels || !_map.ShowTrails;
            Side.Button(anyOff ? "Show everything" : "Everything is shown", () =>
            {
                LayerFilter.ShowAll(); _map.ShowLabels = true; _map.ShowTrails = true;
                ApplyLayerFilter(); ShowPageNow("layers");
            }, anyOff);
            Side.Text(hidden > 0 ? hidden + " item" + (hidden == 1 ? " is" : "s are") + " hidden now. You and whatever you select are always shown."
                                 : "Untick what you don't want on the map. You and whatever you select are always shown.", Color.Gray, 12);

            string N(string id) => count.TryGetValue(id, out int v) && v > 0 ? "  (" + v + ")" : "";
            void Switch(string id, string name, bool on, Action<bool> set)
                => Side.Add(new SwitchItem { Text = name, Value = on, Changed = v => { set(v); ApplyLayerFilter(); ShowPage("layers"); } });

            foreach (var group in new[] { LayerFilter.SideGroup, LayerFilter.KindGroup })
            {
                Side.Heading(group == LayerFilter.SideGroup ? "Sides (units, markers and symbols)" : "What");
                foreach (var l in LayerFilter.Builtin.Where(x => x.Group == group))
                {
                    string id = l.Id;
                    Switch(id, l.Name + N(id), !LayerFilter.IsHidden(id), v => LayerFilter.Set(id, v));
                    if (id == "api")   // one switch per mod that sent markers through ArmaTAK's marker API
                        foreach (var tag in count.Keys.Where(k => k.StartsWith("api:")).OrderBy(k => k))
                        {
                            string key = tag;
                            Switch(key, "    " + tag.Substring(4) + N(key), !LayerFilter.IsHidden(key), v => LayerFilter.Set(key, v));
                        }
                }
            }

            Side.Heading("On the map");
            Switch("trails", "Trails", _map.ShowTrails, v => _map.ShowTrails = v);
            Switch("labels", "Labels", _map.ShowLabels, v => _map.ShowLabels = v);

            var layers = PluginLayersForFilter().ToList();
            Side.Heading("Plugin layers");
            if (layers.Count == 0) Side.Text("No plugin is drawing on the map. Plugins you turn on in Settings > Plugins list their layers here.", Color.Gray, 12);
            foreach (var (key, name) in layers)
            {
                string k = key;
                Switch(k, name, !LayerFilter.IsHidden(k), v => LayerFilter.Set(k, v));
            }
            Side.Text("Remembered between sessions (HiddenLayers= in settings.ini). Hiding something only takes it off this map: nothing is deleted or sent.", Color.Gray, 12);
        }
    }
}
