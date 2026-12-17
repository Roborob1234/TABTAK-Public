using System;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// Radios > WaveRelay (Rob, v0.9.9): the MPU-5 radio of Cole's Iceman ATAK Enhancements, driven from the tablet.
    /// ArmaTAK keeps the state and applies it to ACRE (Cole's own Wave Relay when it is loaded, ArmaTAK's fork of it
    /// otherwise); this page shows what ArmaTAK reports and sends "wr*" commands back. Nothing changes here until
    /// ArmaTAK answers, so the page always shows what the radio is really doing.
    /// The Wave Relay design (16 talkgroups, TX1-TX4, monitoring with ear and volume, banks, gateway, the mesh) is
    /// Cole's, used with his permission.
    /// </summary>
    public partial class MainForm
    {
        int _wrTg = 1;          // the talkgroup selected on the grid
        int _wrSlot = 1;        // the TX slot "SET TX" puts it on
        string _wrBankEntry;    // a bank being dialled, until SET BANK
        DateTime _wrMeshAsked;

        WaveRelayState Wr => _store.WaveRelay;

        void SendWr(string cmd, string value = "") => SendRadio(cmd, "", value);

        static string Pct(double v) => Math.Round(v * 100).ToString(CultureInfo.InvariantCulture) + " %";

        /// <summary>What the grid writes under a talkgroup: "TX2", "MON L 75%", "EMERG".</summary>
        string WrTags(int tg)
        {
            var parts = new System.Collections.Generic.List<string>();
            int slot = Wr.SlotOf(tg);
            if (slot > 0) parts.Add("TX" + slot);
            var m = Wr.Monitor(tg);
            if (m != null) parts.Add("MON " + (m.Ear == "BOTH" ? "B" : m.Ear) + (m.Volume < 0.995 ? " " + Math.Round(m.Volume * 100) + "%" : ""));
            if (tg == 16 && parts.Count == 0) parts.Add("EMERG");
            return parts.Count > 0 ? string.Join(" ", parts) : " ";
        }

        void BuildWaveRelayPage()
        {
            Side.Title = "WaveRelay · MPU-5";
            int version = Wr.Version;
            _refreshPage = () => { if (Wr.Version != version) ShowPageNow("waverelay"); };
            if (!Wr.Received || DateTime.UtcNow - Wr.ReceivedUtc > TimeSpan.FromSeconds(30)) SendWrOnce();

            if (!Wr.Received || Wr.Mode.Length == 0 || !Wr.HasRadio)
            {
                Side.Text(!Wr.Received
                    ? "No MPU-5 data from ArmaTAK yet.\n\nIt needs ArmaTAK with Wave Relay, connected to this tablet, with Addon Options > ArmaTAK > MPU-5 Wave Relay on TABTAK on."
                    : Wr.Mode.Length == 0 ? "The MPU-5 radio isn't loaded. It comes with Cole's Iceman ATAK Enhancements (the ACRE MPU-5 addon)."
                    : "You carry no MPU-5. Take one from the arsenal (ACRE MPU-5), then it shows here.", Color.Gainsboro, 13);
                Side.Button("Ask ArmaTAK again", () => SendWr("wrGetState"));
                if (_radioNote != null) Side.Text(_radioNote, Color.Orange, 12);
                Side.Button("< Radios", () => ShowPage("radios"));
                return;
            }

            // The display: bank, nodes, TX slots, what is on air.
            string Slot(int s) => Wr.Tx[s] > 0 ? $"TX{s + 1} TG{Wr.Tx[s]}" : $"TX{s + 1} --";
            string onAir = Wr.Transmitting && Wr.ActiveSlot > 0 ? $"TX  TG{Wr.ActiveTg} on TX{Wr.ActiveSlot}" : $"TG{Wr.ActiveTg} selected" + (Wr.SlotOf(Wr.ActiveTg) > 0 ? $" (TX{Wr.SlotOf(Wr.ActiveTg)})" : "");
            Side.Add(new KduDisplayItem
            {
                Lines = new[]
                {
                    $"BANK {Wr.Bank}  {Wr.Nodes} NODE{(Wr.Nodes == 1 ? "" : "S")}",
                    $"{Slot(0)}  {Slot(1)}",
                    $"{Slot(2)}  {Slot(3)}",
                    onAir,
                    "GATEWAY " + (Wr.Gateway ? "ON" : "OFF") + (Wr.Mode == "iceman" ? "  ICEMAN WR" : ""),
                },
                Transmitting = Wr.Transmitting,
            });

            // TX slot "SET TX" puts the selected talkgroup on.
            var slots = Side.Add(new KeyGridItem { Columns = 4, KeyHeight = 40 });
            for (int s = 1; s <= 4; s++)
            {
                int slot = s;
                slots.Key("TX" + slot, () => { _wrSlot = slot; ShowPageNow("waverelay"); }, Wr.Tx[slot - 1] > 0 ? "TG" + Wr.Tx[slot - 1] : "–", slot == _wrSlot);
            }

            // The 16 talkgroups.
            var grid = Side.Add(new KeyGridItem { Columns = 4, KeyHeight = 44 });
            for (int tg = 1; tg <= 16; tg++)
            {
                int n = tg;
                var k = grid.Key("TG" + n, () => { _wrTg = n; ShowPageNow("waverelay"); }, WrTags(n), n == _wrTg);
                k.Dim = Wr.SlotOf(n) == 0 && Wr.Monitor(n) == null && n != 16;
            }

            // What the selected talkgroup is doing, and what can change.
            int sel = _wrTg, onSlot = Wr.SlotOf(sel);
            var mon = Wr.Monitor(sel);
            Side.Text($"TG{sel}" + (sel == 16 ? " (emergency all-call, always heard)" : "") + " · "
                      + (onSlot > 0 ? $"on TX{onSlot}" : "on no TX slot") + " · "
                      + (mon != null ? $"monitored, {(mon.Ear == "BOTH" ? "both ears" : mon.Ear == "L" ? "left ear" : "right ear")}, {Pct(mon.Volume)}" : "not monitored"), Color.Gainsboro, 12.5f);
            var keys = Side.Add(new KeyGridItem { Columns = 3, KeyHeight = 40 });
            if (onSlot == _wrSlot) keys.Key($"CLEAR TX{_wrSlot}", () => SendWr("wrSetTx", _wrSlot + ":0"));
            else keys.Key($"SET TX{_wrSlot}", () => SendWr("wrSetTx", _wrSlot + ":" + sel), Wr.Tx[_wrSlot - 1] > 0 ? "replaces TG" + Wr.Tx[_wrSlot - 1] : null);
            keys.Key(mon != null ? "STOP MON" : "MONITOR", () => SendWr("wrMonitor", sel + ":" + (mon != null ? "0" : "1")), null, mon != null);
            keys.Key("GATEWAY", () => SendWr("wrGateway", Wr.Gateway ? "0" : "1"), Wr.Gateway ? "ON" : "OFF", Wr.Gateway);
            foreach (var ear in new[] { "L", "BOTH", "R" })
            {
                string e = ear;
                keys.Key("EAR " + e, () => SendWr("wrEar", sel + ":" + e), null, mon != null && mon.Ear == e);
            }
            double vol = mon?.Volume ?? 1;
            keys.Key("VOL −", () => SendWr("wrVolume", sel + ":" + Math.Max(0.25, vol - 0.25).ToString("0.##", CultureInfo.InvariantCulture)));
            keys.Key("VOLUME", null, mon != null ? Pct(vol) : "not monitored");
            keys.Key("VOL +", () => SendWr("wrVolume", sel + ":" + Math.Min(1, vol + 0.25).ToString("0.##", CultureInfo.InvariantCulture)));

            // Frequency bank: each bank keeps its own TX slots and monitor list.
            double cur = double.TryParse(_wrBankEntry ?? Wr.Bank, NumberStyles.Float, CultureInfo.InvariantCulture, out double b) ? b : 32;
            string Bank(double v) => Math.Max(30, Math.Min(511.5, Math.Round(v, 1))).ToString("0.0", CultureInfo.InvariantCulture);
            var bank = Side.Add(new KeyGridItem { Columns = 4, KeyHeight = 38 });
            foreach (var step in new[] { -1.0, -0.1, 0.1, 1.0 })
            {
                double st = step;
                bank.Key((st > 0 ? "+" : "−") + Math.Abs(st).ToString("0.0", CultureInfo.InvariantCulture), () => { _wrBankEntry = Bank(cur + st); ShowPageNow("waverelay"); });
            }
            if (_wrBankEntry != null && _wrBankEntry != Wr.Bank)
            {
                string entry = _wrBankEntry;
                Side.Button($"Set bank {entry} (now {Wr.Bank})", () => { SendWr("wrBank", entry); _wrBankEntry = null; }, true);
            }
            var others = Wr.Banks.Where(x => x != Wr.Bank).Take(8).ToList();
            if (others.Count > 0)
            {
                var known = Side.Add(new KeyGridItem { Columns = 4, KeyHeight = 34 });
                foreach (var o in others) { string ob = o; known.Key(ob, () => { SendWr("wrBank", ob); _wrBankEntry = null; }, "bank"); }
            }

            if (_radioNote != null) Side.Text(_radioNote, Color.Orange, 12);
            else if (Wr.Error.Length > 0) Side.Text(Wr.Error, Color.Orange, 12);
            Side.Button($"Mesh ({Wr.Nodes} node{(Wr.Nodes == 1 ? "" : "s")} reachable)", () => ShowPage("waverelay-mesh"));
            Side.Text("Talk with your MPU-5 TX1-TX4 keys in Arma (Options > Controls > Configure Addons > ArmaTAK, or Iceman ATAK when Cole's Wave Relay is loaded). " +
                      "Each key talks on its slot's talkgroup; you hear the talkgroups you monitor, and TG16 always.", Color.Gray, 11.5f);
            Side.Text("Wave Relay by Cole (Iceman ATAK Enhancements), used with his permission.", Color.DimGray, 10.5f);
            Side.Button("< Radios", () => ShowPage("radios"));
        }

        DateTime _wrAskedState;
        void SendWrOnce()
        {
            if (DateTime.UtcNow - _wrAskedState < TimeSpan.FromSeconds(10)) return;
            _wrAskedState = DateTime.UtcNow;
            SendWr("wrGetState");
        }

        void BuildWaveRelayMeshPage()
        {
            Side.Title = "Wave Relay mesh";
            int version = Wr.Version;
            // ArmaTAK sends the mesh for 30 s after each ask: ask again every 10 s while this page is open.
            if (DateTime.UtcNow - _wrMeshAsked > TimeSpan.FromSeconds(10)) { _wrMeshAsked = DateTime.UtcNow; SendWr("wrMesh"); }
            _refreshPage = () =>
            {
                if (Wr.Version != version || DateTime.UtcNow - _wrMeshAsked > TimeSpan.FromSeconds(10)) ShowPageNow("waverelay-mesh");
            };
            var nodes = Wr.Mesh;
            if (Wr.MeshUtc == default(DateTime))
            {
                Side.Text("Asking ArmaTAK for the mesh…", Color.Gainsboro, 13);
                if (_radioNote != null) Side.Text(_radioNote, Color.Orange, 12);
                Side.Button("< WaveRelay", () => ShowPage("waverelay"));
                return;
            }
            int reach = nodes.Count(n => n.Reachable && n.Hops > 0);
            int age = (int)Math.Max(0, (DateTime.UtcNow - Wr.MeshUtc).TotalSeconds);
            Side.Text($"Bank {Wr.Bank} · {reach} of {Math.Max(0, nodes.Count - 1)} nodes reachable · updated {age} s ago. Tap a node to show it on the map.", Color.Gainsboro, 12.5f);
            var table = Side.Add(new TableItem { Columns = new[] { "Node", "Hops", "Q", "Mbps" }, Weights = new[] { 52f, 14f, 16f, 18f }, Empty = "No nodes." });
            foreach (var n in nodes)
            {
                var node = n;
                string kind = n.Kind == "gsa" ? " (spike)" : n.Kind == "satcom" ? " (SATCOM)" : n.Kind == "aircraft" ? " (air)" : "";
                table.Rows.Add(new TableRow
                {
                    Cells = new[]
                    {
                        n.Name + kind + (n.Gateway ? " · GW" : ""),
                        n.Hops == 0 ? "you" : n.Reachable ? n.Hops.ToString(CultureInfo.InvariantCulture) : "–",
                        n.Reachable ? n.Quality + "%" : "–",
                        n.Reachable ? n.Mbps.ToString("0.#", CultureInfo.InvariantCulture) : "–",
                    },
                    Color = !n.Reachable ? Color.Gray : n.Quality >= 55 ? Color.FromArgb(80, 220, 120) : Color.Orange,
                    OnClick = () =>
                    {
                        if (node.Lat == 0 && node.Lon == 0) return;
                        _map.FollowSelf = false;
                        _map.CenterOn(node.Lat, node.Lon);
                        _map.Invalidate();
                    },
                });
            }
            Side.Text("Green: good link (quality 55 % or more). Orange: degraded. Grey: out of reach. Throughput halves with each relay hop (server setting).", Color.Gray, 11.5f);
            Side.Button("< WaveRelay", () => ShowPage("waverelay"));
        }
    }
}
