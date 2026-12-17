using System;
using System.Drawing;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// Radios (Rob, v0.9.0): a main-menu tile with two radio apps. Harris is a KDU-style panel for the player's
    /// ACRE2 radios through ArmaTAK's radio bridge: every radio the player carries (5 or more), its channel and
    /// net name, frequencies, volume, ear, audio source, the active radio and the three alternate PTT keys.
    /// WaveRelay (v0.9.9) is the MPU-5 / Wave Relay panel, in WaveRelay.cs.
    /// </summary>
    public partial class MainForm
    {
        string _kduRadio;      // the radio shown on the KDU
        string _kduEntry = ""; // digits typed for a channel, until ENT
        string _radioNote;     // what the last command did, or why it failed

        RadioState Radio => _store.Radio;

        /// <summary>ACRE's audio source names in plain words (Rob, 7 Dec): TOPAUDIO = Headset (top), INTAUDIO = Speaker (int).</summary>
        public static string AudioLabel(string source)
        {
            switch (source)
            {
                case "TOPAUDIO": return "Headset (top)";
                case "INTAUDIO": case "INTSPEAKER": return "Speaker (int)";
                case "HEADSET": return "Headset";
                case "SIDEAUDIO": return "Headset (side)";
                case "TOPSIDETON": return "Headset (top, sidetone)";
                case "SIDESIDETON": return "Headset (side, sidetone)";
                default: return source;
            }
        }

        void SendRadio(string cmd, string radio = "", string value = "")
        {
            string err = CotWriter.Send(_settings.ChatHost, _settings.ChatPort, Radio.Command(cmd, radio, value));
            _radioNote = err != null ? "Could not reach ArmaTAK: " + err : null;
        }

        void BuildRadiosPage()
        {
            Side.Title = "Radios";
            Side.Button("Harris", () => ShowPage("harris"), true);
            Side.Text("KDU-style control of your ACRE radios: every radio you carry, its channel and net, volume, ear, active radio and PTT keys.", Color.Gray, 12);
            Side.Button("WaveRelay", () => ShowPage("waverelay"));
            Side.Text("MPU-5 talkgroups on TX1-TX4, monitoring with ear and volume, frequency bank, gateway and the Wave Relay mesh.", Color.Gray, 12);
        }

        void BuildHarrisPage()
        {
            Side.Title = "Harris KDU";
            int version = Radio.Version;
            _refreshPage = () => { if (Radio.Version != version) ShowPageNow("harris"); };
            if (!Radio.Received || !Radio.Acre || Radio.Radios.Count == 0)
            {
                Side.Text(!Radio.Received
                    ? "No radio data from ArmaTAK yet.\n\nIt needs ArmaTAK with the radio bridge, connected to this tablet, with Addon Options > ArmaTAK > ACRE radios on TABTAK on, and ACRE2 loaded."
                    : !Radio.Acre ? "ACRE2 is starting, or isn't loaded." : "You carry no ACRE radios.", Color.Gainsboro, 13);
                Side.Button("Ask ArmaTAK again", () => SendRadio("getState"));
                if (_radioNote != null) Side.Text(_radioNote, Color.Orange, 12);
                Side.Button("< Radios", () => ShowPage("radios"));
                return;
            }

            var radios = Radio.Radios;
            var r = radios.FirstOrDefault(x => x.Id == _kduRadio) ?? radios.FirstOrDefault(x => x.Id == Radio.Active) ?? radios[0];
            if (r.Id != _kduRadio) { _kduRadio = r.Id; _kduEntry = ""; }
            string id = r.Id;

            // One tab per radio, with what it is doing: active (main PTT) or on alternate PTT 1-3.
            var tabs = Side.Add(new KeyGridItem { Columns = 3, KeyHeight = 44 });
            foreach (var x in radios)
            {
                string xid = x.Id;
                int slot = Radio.PttSlot(xid);
                string sub = (xid == Radio.Active ? "ACTIVE" : "") + (slot > 0 ? (xid == Radio.Active ? " · " : "") + "PTT " + slot : "");
                var k = tabs.Key(x.Short, () => { _kduRadio = xid; _kduEntry = ""; ShowPageNow("harris"); }, sub.Length > 0 ? sub : " ", xid == id);
                k.Dim = x.On == 0;
            }

            // The display.
            string ch = r.Channel < 0 ? "knob-tuned" : _kduEntry.Length > 0 ? ("CH " + _kduEntry + "_").PadRight(8) : $"CH {r.Channel:00}";
            string bar = new string('#', (int)Math.Round(r.Volume * 10)).PadRight(10, '-');
            string ear = r.Ear == "LEFT" ? "L" : r.Ear == "RIGHT" ? "R" : "C";
            var lines = new System.Collections.Generic.List<string>
            {
                $"{r.Name}  #{r.Number}",
                $"{ch}  {r.Label}".TrimEnd(),
            };
            if (r.TxMhz.Length > 0 || r.RxMhz.Length > 0) lines.Add($"TX {r.TxMhz}  RX {r.RxMhz}");
            lines.Add($"VOL {bar}  EAR {ear}");
            lines.Add((r.On == 0 ? "OFF" : r.On == 1 ? "ON " : "   ") + (id == Radio.Active ? "  ACTIVE" : "") + (Radio.PttSlot(id) > 0 ? "  PTT " + Radio.PttSlot(id) : "")
                      + (r.Source.Length > 0 ? "  " + AudioLabel(r.Source) : ""));
            Side.Add(new KduDisplayItem { Lines = lines.ToArray(), Transmitting = Radio.Transmitting });

            // Keypad: digits pick a channel (ENT sends it), CH+/- step, VOL+/- by 10 %.
            var pad = Side.Add(new KeyGridItem { Columns = 4, KeyHeight = 42 });
            void Digit(string d) => pad.Key(d, () => { if (r.Channel >= 0 && _kduEntry.Length < 3) _kduEntry += d; ShowPageNow("harris"); });
            int last = Math.Max(1, r.Channels);
            Digit("1"); Digit("2"); Digit("3");
            pad.Key("CH+", () => { if (r.Channel >= 0) SendRadio("setChannel", id, (r.Channel >= last ? 1 : r.Channel + 1).ToString()); });
            Digit("4"); Digit("5"); Digit("6");
            pad.Key("CH-", () => { if (r.Channel >= 0) SendRadio("setChannel", id, (r.Channel <= 1 ? last : r.Channel - 1).ToString()); });
            Digit("7"); Digit("8"); Digit("9");
            pad.Key("VOL+", () => SendRadio("volume", id, Math.Min(1, Math.Round(r.Volume + 0.1, 2)).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            pad.Key("CLR", () => { _kduEntry = ""; ShowPageNow("harris"); });
            Digit("0");
            pad.Key("ENT", () =>
            {
                if (int.TryParse(_kduEntry, out int n) && n >= 1 && (r.Channels == 0 || n <= r.Channels)) SendRadio("setChannel", id, n.ToString());
                else if (_kduEntry.Length > 0) _radioNote = $"No channel {_kduEntry} on this radio (1-{last}).";
                _kduEntry = ""; ShowPageNow("harris");
            });
            pad.Key("VOL-", () => SendRadio("volume", id, Math.Max(0, Math.Round(r.Volume - 0.1, 2)).ToString(System.Globalization.CultureInfo.InvariantCulture)));

            // Soft keys.
            var soft = Side.Add(new KeyGridItem { Columns = 3, KeyHeight = 40 });
            soft.Key("EAR L", () => SendRadio("ear", id, "LEFT"), null, r.Ear == "LEFT");
            soft.Key("EAR C", () => SendRadio("ear", id, "CENTER"), null, r.Ear == "CENTER");
            soft.Key("EAR R", () => SendRadio("ear", id, "RIGHT"), null, r.Ear == "RIGHT");
            for (int s = 1; s <= 3; s++) { int slot = s; soft.Key("PTT " + slot, () => SendRadio("ptt", id, slot.ToString()), null, Radio.PttSlot(id) == slot); }
            soft.Key("MAKE ACTIVE", () => SendRadio("active", id), null, id == Radio.Active);
            soft.Key("CH LIST", () => { if (Radio.Channels(id) == null) SendRadio("getChannels", id); ShowPage("harris-ch"); });
            if (r.Sources.Length > 1)
            {
                int i = Array.IndexOf(r.Sources, r.Source);
                string next = r.Sources[(i + 1) % r.Sources.Length];
                soft.Key("AUDIO", () => SendRadio("source", id, next), r.Source.Length > 0 ? AudioLabel(r.Source) : " ");
            }

            if (_radioNote != null) Side.Text(_radioNote, Color.Orange, 12);
            else if (Radio.Error.Length > 0) Side.Text(Radio.Error, Color.Orange, 12);
            Side.Text("Talk with your ACRE keys: PTT 1-3 are ACRE's alternate PTT keys, and the main PTT key talks on the ACTIVE radio. ACRE can't key a radio or switch it on or off from outside, so those stay in Arma.", Color.Gray, 11.5f);
            Side.Button("< Radios", () => ShowPage("radios"));
        }

        void BuildHarrisChannelsPage()
        {
            var r = Radio.Radios.FirstOrDefault(x => x.Id == _kduRadio);
            Side.Title = r != null ? r.Short + " channels" : "Channels";
            int version = Radio.Version;
            _refreshPage = () => { if (Radio.Version != version) ShowPageNow("harris-ch"); };
            var list = r == null ? null : Radio.Channels(r.Id);
            if (r == null || list == null || list.Count == 0)
            {
                Side.Text(r == null ? "That radio is gone." : "Asking ArmaTAK for the channel list…", Color.Gainsboro, 13);
                Side.Button("< Back", () => ShowPage("harris"));
                return;
            }
            string id = r.Id;
            var table = Side.Add(new TableItem { Columns = new[] { "CH", "Net", "MHz" }, Weights = new[] { 14f, 56f, 30f }, Empty = "" });
            foreach (var c in list)
            {
                int n = c.N;
                table.Rows.Add(new TableRow
                {
                    Cells = new[] { n.ToString("00"), c.Label, c.TxMhz },
                    Color = n == r.Channel ? Color.FromArgb(80, 220, 120) : Color.Gainsboro,
                    OnClick = () => { SendRadio("setChannel", id, n.ToString()); ShowPage("harris"); },
                });
            }
            Side.Button("< Back", () => ShowPage("harris"));
        }
    }
}
