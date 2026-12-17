using System;
using System.Drawing;

namespace ArmaTakMap
{
    /// <summary>v0.9.37 (Rob): tells you when a newer TABTAK is out. See UpdateCheck.cs.</summary>
    public partial class MainForm
    {
        UpdateInfo _update;                 // the last answer (null = none yet)
        string _updateErr;                  // why the last check failed
        bool _updateChecking, _updateToastShown;
        DateTime _updateLast = DateTime.MinValue, _updateCheckedAt = DateTime.MinValue;
        readonly DateTime _openedAt = DateTime.UtcNow;

        /// <summary>From the 250 ms tick: first check 5 s after start, then once a day.</summary>
        void UpdateTick()
        {
            if (!_settings.UpdateCheck || _updateChecking) return;
            if (DateTime.UtcNow - _openedAt < TimeSpan.FromSeconds(5)) return;
            if (DateTime.UtcNow - _updateLast < TimeSpan.FromHours(24)) return;
            CheckForUpdate(false);
        }

        void CheckForUpdate(bool manual)
        {
            if (_updateChecking) return;
            _updateChecking = true; _updateLast = DateTime.UtcNow;
            string url = _settings.UpdateUrl;
            new System.Threading.Thread(() =>
            {
                UpdateInfo got = null; string err = null;
                try { got = UpdateCheck.Fetch(url); }
                catch (Exception ex) { err = ex.Message; }
                try { BeginInvoke((Action)(() => UpdateArrived(got, err, manual))); }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        void UpdateArrived(UpdateInfo got, string err, bool manual)
        {
            _updateChecking = false; _updateCheckedAt = DateTime.Now;
            _updateErr = err;
            if (got != null) _update = got;
            if (err != null) AppLog.Add("Update check (" + _settings.UpdateUrl + "): " + err);
            else AppLog.Info("Update check: latest TABTAK is " + got.Version + ", this is " + Settings.AppVersion + ".");
            bool newer = UpdateCheck.IsNewer(_update, Settings.AppVersion);
            if (newer && (manual || !_updateToastShown))
            {
                _updateToastShown = true;
                _map.Toast = "TABTAK " + _update.Version + " is out (you have " + Settings.AppVersion + "). Tap here to see it.";
                _map.ToastUntil = DateTime.UtcNow.AddSeconds(manual ? 8 : 30);
                _map.ToastClicked = () => ShowPage("update");
                _map.Invalidate();
            }
            else if (manual && err == null) Toast("TABTAK " + Settings.AppVersion + " is the latest version.");
            if (_page == "update" || _page == "settings") ShowPageNow(_page);
        }

        /// <summary>One line for Settings > About and the update page.</summary>
        string UpdateStatus()
        {
            if (_updateChecking) return "Checking for a newer version…";
            if (UpdateCheck.IsNewer(_update, Settings.AppVersion)) return "TABTAK " + _update.Version + " is available (you have " + Settings.AppVersion + ").";
            if (_updateErr != null) return "Could not check for updates (" + _updateErr + ").";
            if (_update != null) return "This is the latest version (checked " + _updateCheckedAt.ToString("HH:mm") + ").";
            return _settings.UpdateCheck ? "Not checked yet." : "Automatic update checks are off.";
        }

        void BuildUpdatePage()
        {
            Side.Title = "Updates";
            Side.Text("This is TABTAK " + Settings.AppVersion + ".", Color.White, 13);
            bool newer = UpdateCheck.IsNewer(_update, Settings.AppVersion);
            Side.Text(UpdateStatus(), newer ? Color.Orange : _updateErr != null ? Color.Orange : Color.Gray, 12.5f);
            if (newer)
            {
                if (!string.IsNullOrWhiteSpace(_update.Notes)) Side.Text("What's new: " + _update.Notes, Color.Gainsboro, 12);
                string page = UpdateCheck.SafePage(_update.Url) ? _update.Url : UpdateCheck.DefaultPage;
                Side.Button("Open the download page", () =>
                {
                    try { System.Diagnostics.Process.Start(page); }
                    catch (Exception ex) { Toast("Could not open " + page + ": " + ex.Message); }
                }, accent: true);
                Side.Text(page, Color.Gray, 11);
                Side.Text("Close TABTAK, replace TABTAK.exe with the new one, and start it again. Your settings, markers and maps are kept.", Color.Gray, 12);
            }
            Side.Button(_updateChecking ? "Checking…" : "Check now", () => { CheckForUpdate(true); ShowPageNow("update"); });
            Side.Button("Check automatically: " + (_settings.UpdateCheck ? "on" : "off"), () =>
            {
                _settings.UpdateCheck = !_settings.UpdateCheck; _settings.Save();
                AppLog.Info("UpdateCheck " + (_settings.UpdateCheck ? "on" : "off"));
                ShowPage("update");
            }, _settings.UpdateCheck);
            Side.Text("TABTAK looks for a newer version when it starts and once a day. It only tells you: nothing is downloaded or installed.", Color.Gray, 12);
            Side.Button("< Back to Settings", () => ShowPage("settings"));
        }
    }
}
