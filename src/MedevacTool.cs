using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// The MEDEVAC / CASEVAC request tool (Rob, v0.9.34): a 9-line MEDEVAC with the HLZ brief and ZMIST casualty
    /// cards, built on the map and sent in ATAK's own CoT (see Medevac.cs). ATAK and WinTAK open it as their MEDEVAC
    /// 9-line, ArmaTAK draws it on the Arma map (marker_CCP) and relays it to the other players' devices. Requests
    /// from others are read out on their details page, and a new one pops a toast.
    /// </summary>
    public partial class MainForm
    {
        Medevac _med;                 // the request being built
        string _medUid;               // its uid once sent (editing re-sends with the same uid)
        double _medLat = double.NaN, _medLon = double.NaN, _medHae = double.NaN;
        string _medNote;              // what the last send did, or what is missing
        readonly HashSet<string> _medSeen = new HashSet<string>();

        /// <summary>Main menu / top bar: opens the form (a new request if none is in progress).</summary>
        void OpenMedevacTool()
        {
            if (_page != null && _page.StartsWith("medevac")) { ClosePanel(); return; }
            if (_med == null) NewMedevac();
            ShowPage("medevac");
        }

        void NewMedevac()
        {
            int n = 1;
            var titles = new HashSet<string>(MyMarkers.Where(m => m.Medevac != null).Select(m => m.Medevac.Title));
            while (titles.Contains("MEDEVAC " + n) || titles.Contains("CASEVAC " + n)) n++;
            _med = new Medevac { Title = "MEDEVAC " + n, Callsign = MyName, SenderUid = _store.SelfUid ?? MyUid, SenderCallsign = MyName };
            _medUid = null; _medNote = null;
            _medLat = _medLon = _medHae = double.NaN;
            // Line 1 defaults to where I am (ATAK drops it at the self marker too); move it to the HLZ.
            if (_store.Self?.Event is CotEvent me) SetMedevacSite(me.Lat, me.Lon);
        }

        /// <summary>Opens one of your sent requests in the form, to change and send again.</summary>
        void EditMedevac(CotEvent t)
        {
            _med = t.Medevac.Clone();
            _medUid = t.Uid; _medNote = null;
            _medLat = t.Lat; _medLon = t.Lon; _medHae = t.Hae;
            ShowPage("medevac");
        }

        /// <summary>The pick-up site. Its height comes from the map's elevation data when that covers the spot.</summary>
        void SetMedevacSite(double lat, double lon)
        {
            _medLat = lat; _medLon = lon;
            double ground = _map.Elevation?.Sample(lat, lon) ?? double.NaN;
            _medHae = double.IsNaN(ground) ? double.NaN : ground + Geoid.Undulation(lat, lon);
        }

        void PickMedevacSite()
        {
            _map.PlaceHint = "Tap the pick-up site (HLZ).";
            _map.PlaceAt = (lat, lon) => { SetMedevacSite(lat, lon); _medNote = null; ShowPage("medevac"); };
            _map.Invalidate();
        }

        /// <summary>A count with − / + (no typing on the tablet).</summary>
        void MedCounter(string label, Func<int> get, Action<int> set)
        {
            Side.Button($"{label}: {get()}    +", () => { set(Math.Min(99, get() + 1)); ShowPageNow(_page); }, get() > 0, half: true);
            Side.Button("−", () => { set(Math.Max(0, get() - 1)); ShowPageNow(_page); }, half: true);
        }

        FieldItem MedField(string label, string value, Action<string> changed, bool numeric = false)
        {
            if (label != null) Side.Text(label, Color.Silver, 12);
            var f = Side.Add(new FieldItem { Value = value ?? "", FreeText = !numeric, Numeric = numeric, MaxLength = 120 });
            f.Changed = () => changed(f.Value);
            return f;
        }

        void BuildMedevacPage()
        {
            if (_med == null) NewMedevac();
            var m = _med;
            Side.Title = m.Kind + " request";
            Side.Text($"{m.Title}{(_medUid != null ? "  ·  sent" : "")}. A 9-line {m.Kind} request in ATAK's form: ATAK and WinTAK open it as their MEDEVAC 9-line, ArmaTAK puts it on the Arma map and passes it to the other players.", Color.Gray, 12);
            Side.Button("MEDEVAC", () => { if (m.Title.StartsWith("CASEVAC ")) m.Title = "MEDEVAC " + m.Title.Substring(8); m.Casevac = false; ShowPageNow("medevac"); }, !m.Casevac, half: true);
            Side.Button("CASEVAC", () => { if (m.Title.StartsWith("MEDEVAC ")) m.Title = "CASEVAC " + m.Title.Substring(8); m.Casevac = true; ShowPageNow("medevac"); }, m.Casevac, half: true);
            MedField("Title (the label on the map)", m.Title, v => m.Title = v.Trim());

            Side.Heading("1  Pick-up site");
            if (double.IsNaN(_medLat)) Side.Text("Not set.", Color.Gainsboro, 13);
            else
            {
                double msl = double.IsNaN(_medHae) ? double.NaN : Geoid.MslFromHae(_medHae, _medLat, _medLon);
                Side.Text($"{Mgrs.FromLatLon(_medLat, _medLon)}\nElevation {(double.IsNaN(msl) ? "unknown (no elevation data here)" : Units.FtMsl(msl))}", Color.Gainsboro, 13);
            }
            Side.Button(double.IsNaN(_medLat) ? "Place on map" : "Move on map", PickMedevacSite, double.IsNaN(_medLat), half: true);
            Side.Button("Use my position", () =>
            {
                if (_store.Self?.Event is CotEvent me) { SetMedevacSite(me.Lat, me.Lon); _medNote = null; }
                else _medNote = "Your own position is not known yet: place the site on the map.";
                ShowPageNow("medevac");
            }, half: true);

            Side.Heading("2  Frequency and call sign");
            MedField("Frequency", m.Freq, v => m.Freq = v.Trim());
            MedField("Call sign", m.Callsign, v => m.Callsign = v.Trim());

            Side.Heading("3  Patients by precedence");
            MedCounter("A Urgent", () => m.Urgent, v => m.Urgent = v);
            MedCounter("B Priority", () => m.Priority, v => m.Priority = v);
            MedCounter("C Routine", () => m.Routine, v => m.Routine = v);

            Side.Heading("4  Special equipment");
            bool anyEq = m.Hoist || m.Extraction || m.Ventilator || m.EquipOther;
            Side.Button("A None", () => { m.Hoist = m.Extraction = m.Ventilator = m.EquipOther = false; m.EquipNone = true; ShowPageNow("medevac"); }, !anyEq, half: true);
            Side.Button("B Hoist", () => { m.Hoist = !m.Hoist; ShowPageNow("medevac"); }, m.Hoist, half: true);
            Side.Button("C Extraction equipment", () => { m.Extraction = !m.Extraction; ShowPageNow("medevac"); }, m.Extraction, half: true);
            Side.Button("D Ventilator", () => { m.Ventilator = !m.Ventilator; ShowPageNow("medevac"); }, m.Ventilator, half: true);
            Side.Button("E Other", () => { m.EquipOther = !m.EquipOther; ShowPageNow("medevac"); }, m.EquipOther, half: true);
            if (m.EquipOther) MedField("Other equipment", m.EquipDetail, v => m.EquipDetail = v.Trim());

            Side.Heading("5  Patients by type");
            MedCounter("L Litter", () => m.Litter, v => m.Litter = v);
            MedCounter("A Ambulatory", () => m.Ambulatory, v => m.Ambulatory = v);

            Side.Heading("6  Security at pick-up site");
            for (int i = 0; i < Medevac.SecurityChoices.Length; i++) { int k = i; Side.Button(Medevac.SecurityChoices[i], () => { m.Security = k; ShowPageNow("medevac"); }, m.Security == k); }

            Side.Heading("7  Marking of pick-up site");
            for (int i = 0; i < Medevac.MarkingChoices.Length; i++) { int k = i; Side.Button(Medevac.MarkingChoices[i], () => { m.Marking = k; ShowPageNow("medevac"); }, m.Marking == k, half: true); }
            if (m.Marking == 4) MedField("How it is marked", m.MarkingOther, v => m.MarkingOther = v.Trim());

            Side.Heading("8  Patients by nationality and status");
            MedCounter("A Military (own)", () => m.UsMilitary, v => m.UsMilitary = v);
            MedCounter("B Civilian (own)", () => m.UsCivilian, v => m.UsCivilian = v);
            MedCounter("C Military (other)", () => m.NonUsMilitary, v => m.NonUsMilitary = v);
            MedCounter("D Civilian (other)", () => m.NonUsCivilian, v => m.NonUsCivilian = v);
            MedCounter("E EPW", () => m.Epw, v => m.Epw = v);
            MedCounter("F Child", () => m.Child, v => m.Child = v);

            Side.Heading("9  Terrain at pick-up site");
            bool anyT = m.Slope || m.Rough || m.Loose || m.TerrainOther;
            Side.Button("N None", () => { m.Slope = m.Rough = m.Loose = m.TerrainOther = false; m.TerrainNone = true; ShowPageNow("medevac"); }, !anyT, half: true);
            Side.Button(m.Slope ? "S Slope, down to " + m.SlopeDir : "S Slope", () => { m.Slope = !m.Slope; ShowPageNow("medevac"); }, m.Slope, half: true);
            if (m.Slope)
                Side.Button("Slope faces " + m.SlopeDir + " (tap to turn)", () => { m.SlopeDir = Medevac.Directions[(Array.IndexOf(Medevac.Directions, m.SlopeDir) + 1) % 4]; ShowPageNow("medevac"); });
            Side.Button("R Rough", () => { m.Rough = !m.Rough; ShowPageNow("medevac"); }, m.Rough, half: true);
            Side.Button("L Loose", () => { m.Loose = !m.Loose; ShowPageNow("medevac"); }, m.Loose, half: true);
            Side.Button("O Other", () => { m.TerrainOther = !m.TerrainOther; ShowPageNow("medevac"); }, m.TerrainOther, half: true);
            if (m.TerrainOther) MedField("Other terrain", m.TerrainDetail, v => m.TerrainDetail = v.Trim());

            Side.Heading("HLZ brief (optional)");
            MedField("Obstacles", m.Obstacles, v => m.Obstacles = v.Trim());
            MedField("Winds from", m.WindsFrom, v => m.WindsFrom = v.Trim());
            MedField("Friendlies", m.Friendlies, v => m.Friendlies = v.Trim());
            MedField("Enemy", m.Enemy, v => m.Enemy = v.Trim());
            MedField("Remarks", m.Remarks, v => m.Remarks = v.Trim());

            Side.Heading("Casualties (ZMIST)");
            for (int i = 0; i < m.ZMists.Count; i++)
            {
                int k = i; var z = m.ZMists[i];
                Side.Button($"{z.Title}: {(z.Empty ? "empty" : string.Join(" · ", new[] { z.Z, z.M, z.I }.Where(s => s.Length > 0)))} …", () => ShowPage("medevac-zmist:" + k));
            }
            if (m.ZMists.Count < Medevac.MaxZMists)
                Side.Button("Add casualty (ZMIST)", () =>
                {
                    int n = 1; while (m.ZMists.Any(x => x.Title == "ZMIST" + n)) n++;
                    m.ZMists.Add(new Medevac.ZMist { Title = "ZMIST" + n });
                    ShowPage("medevac-zmist:" + (m.ZMists.Count - 1));
                });

            Side.Heading(_medUid == null ? "Send" : "Send again");
            if (_medNote != null) Side.Text(_medNote, _medNote.StartsWith("Sent") ? SidePanel.Accent : Color.Orange, 13);
            Side.Button(_medUid == null ? "Send " + m.Kind + " request" : "Send updated request", SendMedevac, true);
            Side.Button("New request", () => { NewMedevac(); ShowPageNow("medevac"); }, half: true);
            Side.Button("Close", ClosePanel, half: true);
            Side.Text("Goes to the TAK Server when linked, otherwise to ArmaTAK, which puts it on the Arma map and relays it to the other players' tablets and TAK devices. Elevation is ft MSL.", Color.Gray, 12);
        }

        void BuildMedevacZMistPage(int index)
        {
            if (_med == null || index < 0 || index >= _med.ZMists.Count) { ShowPage("medevac"); return; }
            var z = _med.ZMists[index];
            Side.Title = "Casualty " + z.Title;
            MedField("Name on the card", z.Title, v => { if (v.Trim().Length > 0) z.Title = v.Trim(); });
            MedField("Z  Zap number / battle roster", z.Z, v => z.Z = v.Trim());
            MedField("M  Mechanism of injury", z.M, v => z.M = v.Trim());
            MedField("I  Injuries sustained", z.I, v => z.I = v.Trim());
            MedField("S  Signs and symptoms", z.S, v => z.S = v.Trim());
            MedField("T  Treatment given", z.T, v => z.T = v.Trim());
            Side.Button("Back to the request", () => { Side.Focused = null; ShowPage("medevac"); }, true, half: true);
            Side.Button("Remove casualty", () => { _med.ZMists.RemoveAt(index); ShowPage("medevac"); }, half: true);
        }

        /// <summary>What still has to be set before the request can go, or null.</summary>
        string MedevacProblem()
        {
            if (double.IsNaN(_medLat)) return "Set line 1: place the pick-up site on the map.";
            if (_med.Title.Trim().Length == 0) return "Give the request a title.";
            if (_med.Patients == 0 && _med.Litter + _med.Ambulatory == 0) return "Add at least one patient (line 3 or 5).";
            return null;
        }

        /// <summary>Sends the request (kept with your markers, so it survives a restart and can be deleted from every map).</summary>
        void SendMedevac()
        {
            Side.Focused = null;
            _medNote = MedevacProblem();
            if (_medNote != null) { ShowPageNow("medevac"); return; }
            var m = _med;
            if (m.Callsign.Trim().Length == 0) m.Callsign = MyName;
            m.SenderUid = _store.SelfUid ?? MyUid; m.SenderCallsign = MyName;
            string id = _medUid ?? "TABTAK-med-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            var ev = new CotEvent
            {
                Uid = id, Type = Medevac.CotType, How = "h-g-i-g-o", Lat = _medLat, Lon = _medLon, Hae = _medHae, Callsign = m.Callsign,
                Remarks = m.Remarks, Medevac = m.Clone(), ParentUid = m.SenderUid, Time = DateTime.UtcNow, Stale = DateTime.UtcNow + CotWriter.MarkLife,
            };
            bool ok = PublishMarker(ev);
            _medSeen.Add(id);
            _medUid = id;
            _medNote = ok ? $"Sent {m.Title} at {DateTime.Now:HH:mm}." : "Kept here, but ArmaTAK could not be reached.";
            AppLog.Info($"MEDEVAC request {m.Title} sent (uid {id}, {m.Patients} patients)");
            _map.Select(id);
        }

        /// <summary>The MEDEVAC part of a details page: the 9 lines, and for your own the edit/send buttons.</summary>
        void AddMedevacDetails(Track t)
        {
            var ev = t.Event;
            if (t.Package == MinePackage)
            {
                Side.Button("Edit request…", () => EditMedevac(ev), true, half: true);
                Side.Button("Send again", () => PublishMarker(ev), half: true);
            }
            var m = ev.Medevac;
            Side.Heading($"{m.Kind} request  ·  {m.Title}");
            if (!string.IsNullOrEmpty(m.SenderCallsign) && t.Package != MinePackage) Side.Text("From " + m.SenderCallsign, Color.Silver, 12);
            Side.Text(string.Join("\n", m.Lines(ev.Lat, ev.Lon, ev.Hae)), Color.Gainsboro, 13);
        }

        /// <summary>Every second: a toast for each new MEDEVAC request from someone else (tap it to open the request).</summary>
        void MedevacTick()
        {
            foreach (var t in _store.Snapshot())
            {
                var e = t.Event;
                if (e.Medevac == null || t.Package != null || !_medSeen.Add(e.Uid)) continue;
                string uid = e.Uid;
                string who = string.IsNullOrEmpty(e.Medevac.SenderCallsign) ? e.Medevac.Callsign : e.Medevac.SenderCallsign;
                string text = $"{e.Medevac.Kind} request: {e.Medevac.Title}" + (string.IsNullOrEmpty(who) ? "" : " from " + who)
                              + (e.Medevac.Patients > 0 ? $", {e.Medevac.Patients} patient{(e.Medevac.Patients == 1 ? "" : "s")}" : "") + ". Tap to open.";
                AppLog.Info($"MEDEVAC request received: {e.Medevac.Title} (uid {uid})");
                _map.Toast = text; _map.ToastUntil = DateTime.UtcNow.AddSeconds(20);
                _map.ToastClicked = () => { _map.FollowSelf = false; var tt = Find(uid); if (tt != null) _map.CenterOn(tt.Lat, tt.Lon); _map.Select(uid); };
                _map.Invalidate();
            }
        }
    }
}
