using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ArmaTakMap
{
    /// <summary>
    /// Video feeds on map items (Rob, v0.9.35: "ensure the pilot's stream is attached to their CoT icon"). ArmaTAK
    /// puts a pilot's TGP stream on their aircraft's contact as ATAK's &lt;__video&gt;; ATAK and WinTAK show their
    /// video button for it. TABTAK has no video panel yet, so the item's page and its right-click menu show the
    /// address and open it in an external player (VLC, ffplay, or Windows' own handler).
    /// </summary>
    public partial class MainForm
    {
        /// <summary>The video part of a details page: Watch video (accent), the address, Copy address.</summary>
        void AddVideoButtons(CotEvent ev)
        {
            var v = ev.Video;
            string title = ev.DisplayName + (string.IsNullOrEmpty(v.Alias) || v.Alias == ev.DisplayName ? "" : " - " + v.Alias);
            Side.Button("▶ Watch video", () => Toast(VideoFeed.Open(v, _settings.VideoPlayer, title)), true);
            Side.Text("Video: " + v.Url, Color.Gainsboro, 12);
            Side.Button("Copy video address", () =>
            {
                try { Clipboard.SetText(v.Url); Toast("Video address copied: " + v.Url); }
                catch { Toast("Could not copy. The address is " + v.Url); }
            });
        }

        /// <summary>Right-click / long-press on an item with a video feed: Watch video, Details.</summary>
        IEnumerable<(string Label, Action Run)> VideoContextItems(CotEvent ev)
        {
            if (ev?.Video == null) yield break;
            var v = ev.Video;
            string uid = ev.Uid, name = ev.DisplayName;
            yield return ("▶ Watch video", () => Toast(VideoFeed.Open(v, _settings.VideoPlayer, name)));
            if (ev.NineLine == null && !ev.Type.StartsWith("a-h")) yield return ("Details", () => _map.Select(uid));
        }
    }
}
