using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.32 (Rob: "Add the TIC alert button"): the Emergency tool sends an ATAK emergency (troops in contact, 911,
    /// ring the bell) that ATAK, WinTAK and other TABTAKs show, and shows the ones others send.
    ///
    /// Sending takes two taps on different buttons (choose, then "Send"), so a stray tap on the tablet never raises
    /// one. While it is up it is resent every 5 s with your position (ATAK alerts go stale after 10 s), a red banner
    /// says so and the top-bar button flashes; Cancel sends ATAK's cancel. It goes to the TAK Server when linked and
    /// always to ArmaTAK, which passes it to the other players' TABTAKs and EUDs.
    ///
    /// Incoming alerts: a flashing red banner each (tap: show on the map; ×: take the banner down here), a pulsing red
    /// ring where the sender is, and a list on the Emergency page. They go when the sender cancels.
    /// </summary>
    public partial class MainForm
    {
        Emergency.Kind _sos;               // our alert while it is up, else null
        DateTime _sosSince, _sosSentAt;
        string _sosError;                  // why the last send failed, for the page
        int _sosVersion = -1;

        /// <summary>The uid our position goes out under (ArmaTAK's for us; ours on a TAK Server outside Arma).</summary>
        string SosSelfUid => _store.SelfUid ?? ("TABTAK-" + Environment.MachineName);
        string SosUid => SosSelfUid + Emergency.UidSuffix;

        void InitEmergency()
        {
            _store.Emergencies.OwnUid = () => SosUid;
            _store.Emergencies.Raised += a =>
            {
                if (!IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    try { System.Media.SystemSounds.Hand.Play(); } catch { }
                    _dirty = true;
                    if (_page == "emergency") ShowPageNow("emergency");
                }));
            };
            _store.Emergencies.Cancelled += a =>
            {
                if (!IsHandleCreated) return;
                BeginInvoke((Action)(() => { Toast($"{a.Callsign} cancelled their emergency."); if (_page == "emergency") ShowPageNow("emergency"); }));
            };
        }

        /// <summary>Sends our alert (or its cancel) to the TAK Server when linked, and always to ArmaTAK. Null, or why it failed.</summary>
        string SendSos(string xml)
        {
            bool viaTak = _tak.Send(xml);
            string err = CotWriter.Send(_settings.ChatHost, _settings.ChatPort, xml);
            return viaTak ? null : err;
        }

        string SosCot(bool cancel)
        {
            var self = _store.Self?.Event;
            var (lat, lon) = MyPos;
            double hae = self != null ? self.Hae : double.NaN;
            string type = self?.Type ?? "a-f-G-U-C";
            return cancel ? Emergency.CancelCot(SosSelfUid, type, MyName, lat, lon, hae)
                          : Emergency.AlertCot(_sos, SosSelfUid, type, MyName, lat, lon, hae);
        }

        void RaiseSos(Emergency.Kind kind)
        {
            _sos = kind; _sosSince = DateTime.UtcNow; _sosSentAt = DateTime.UtcNow;
            _sosError = SendSos(SosCot(false));
            AppLog.Warn($"Emergency raised: {kind.Description} ({kind.CotType}, uid {SosUid})" + (_sosError != null ? " - send failed: " + _sosError : ""));
            _dirty = true;
        }

        void CancelSos()
        {
            if (_sos == null) return;
            string xml = SosCot(true);
            _sosError = SendSos(xml);
            SendSos(xml);   // twice: a lost cancel would leave the alert up on everyone else's map until it went stale there
            AppLog.Info($"Emergency cancelled (uid {SosUid})");
            _sos = null;
            _dirty = true;
            Toast("Emergency cancelled.");
        }

        /// <summary>On the 250 ms timer: repeat our alert every 5 s, drop alerts nobody updates, refresh banners.</summary>
        void EmergencyTick()
        {
            if (_sos != null && (DateTime.UtcNow - _sosSentAt).TotalSeconds >= Emergency.RepeatSeconds)
            {
                _sosSentAt = DateTime.UtcNow;
                _sosError = SendSos(SosCot(false));
            }
            if (_store.Emergencies.Expire()) _dirty = true;
            var alerts = _store.Emergencies.Snapshot();
            // Banners and rings flash, so repaint while any are up.
            if (_sos != null || alerts.Count > 0 || _map.AlertBanners.Count > 0 || _map.AlertMarks.Count > 0)
            {
                UpdateAlertBanners(alerts);
                _dirty = true;
            }
            if (_store.Emergencies.Version != _sosVersion) { _sosVersion = _store.Emergencies.Version; if (_page == "emergency") ShowPageNow("emergency"); }
        }

        string AlertWhere(EmergencyAlert a)
        {
            var me = _store.Self?.Event;
            if (me == null || a.Uid == null) return "";
            double d = GeoMath.Distance(me.Lat, me.Lon, a.Lat, a.Lon), b = GeoMath.Bearing(me.Lat, me.Lon, a.Lat, a.Lon);
            return " · " + MapView.RbText(d, b, me.Lat, me.Lon);
        }

        static string Ago(DateTime t)
        {
            var s = DateTime.UtcNow - t;
            return s.TotalSeconds < 60 ? $"{Math.Max(0, (int)s.TotalSeconds)} s ago" : $"{(int)s.TotalMinutes} min ago";
        }

        void UpdateAlertBanners(List<EmergencyAlert> alerts)
        {
            var banners = new List<AlertBanner>();
            if (_sos != null)
                banners.Add(new AlertBanner
                {
                    Own = true,
                    Text = $"YOUR {_sos.Short} ALERT IS OUT · sent every 5 s · tap to cancel it" + (_sosError != null ? " · NOT SENT: " + _sosError : ""),
                    Click = () => ShowPage("emergency"),
                });
            var shown = alerts.Where(a => !a.Dismissed).ToList();
            foreach (var a in shown.Take(3))
            {
                string uid = a.Uid;
                banners.Add(new AlertBanner
                {
                    Text = $"{a.Name}: {a.Callsign}{AlertWhere(a)}" + (shown.Count > 3 && a == shown[2] ? $"  (+{shown.Count - 3} more)" : ""),
                    Click = () => ShowAlert(uid),
                    Dismiss = () => { _store.Emergencies.Dismiss(uid); _dirty = true; },
                });
            }
            _map.AlertBanners = banners;
            _map.AlertMarks = alerts.Select(a => (a.Lat, a.Lon, $"{a.Name} {a.Callsign}")).ToList();
        }

        /// <summary>Centres the map on an alert and opens the sender's page when they are on the map.</summary>
        void ShowAlert(string uid)
        {
            var a = _store.Emergencies.Snapshot().FirstOrDefault(x => x.Uid == uid);
            if (a == null) return;
            _map.FollowSelf = false;
            _map.CenterOn(a.Lat, a.Lon);
            if (a.ParentUid != null && _store.Snapshot().Any(t => t.Event.Uid == a.ParentUid)) _map.Select(a.ParentUid);
            _dirty = true;
        }

        void BuildEmergencyPage()
        {
            Side.Title = "Emergency";
            if (_sos != null)
            {
                Side.Heading("Your alert is out");
                Side.Text($"{_sos.Label}, raised {_sosSince.ToLocalTime():HH:mm:ss} ({Ago(_sosSince)}). Sent again every 5 s with your position until you cancel it.", Color.FromArgb(255, 120, 120));
                if (_sosError != null) Side.Text("Last send failed: " + _sosError, Color.Orange, 12);
                Side.Add(new ButtonItem { Text = "Cancel my alert", OnClick = () => { CancelSos(); ShowPageNow("emergency"); }, Accent = true });
                Side.Text("Cancel takes it off every map (ATAK's cancel).", Color.Gray, 12);
            }
            else
            {
                Side.Heading("Send an alert");
                foreach (var k in Emergency.Kinds)
                {
                    string code = k.Code;
                    Side.Button(k.Label + "…", () => ShowPage("emergency-confirm:" + code));
                }
                Side.Text("Everyone on your side sees it: other TABTAKs, ATAK and WinTAK (through ArmaTAK, or the TAK Server when you are on one). You confirm before anything is sent.", Color.Gray, 12);
            }

            var alerts = _store.Emergencies.Snapshot();
            Side.Heading(alerts.Count == 0 ? "No alerts from others" : "Alerts from others");
            foreach (var a in alerts)
            {
                string uid = a.Uid;
                Side.Text($"{a.Name}: {a.Callsign}{AlertWhere(a)} · since {a.FirstUtc.ToLocalTime():HH:mm:ss}, last {Ago(a.LastUtc)}", Color.FromArgb(255, 120, 120));
                Side.Button("Show " + a.Callsign + " on the map", () => ShowAlert(uid), half: true);
                if (!a.Dismissed) Side.Button("Hide banner", () => { _store.Emergencies.Dismiss(uid); ShowPageNow("emergency"); }, half: true);
            }
            _refreshPage = null;
        }

        void BuildEmergencyConfirmPage(string code)
        {
            var k = Emergency.ByCode(code);
            if (k == null || _sos != null) { ShowPageNow("emergency"); return; }
            Side.Title = "Emergency";
            Side.Heading("Send " + k.Short + "?");
            Side.Text($"Everyone on your side will get ATAK's \"{k.Description}\" alert from {MyName} at your position, repeated until you cancel it.", Color.White);
            Side.Add(new ButtonItem { Text = "Send " + k.Short, Danger = true, OnClick = () => { RaiseSos(k); ShowPage("emergency"); } });
            Side.Button("Back (send nothing)", () => ShowPage("emergency"));
        }
    }
}
