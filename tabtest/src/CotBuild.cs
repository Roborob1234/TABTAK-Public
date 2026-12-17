using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text;

namespace TabTest
{
    /// <summary>Builds CoT XML shaped like what ArmaTAK 1.1.1 sends (same element layout as TABTAK's tests and send_test_cot.py).</summary>
    public static class CotBuild
    {
        public static string T(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        static string N7(double v) => v.ToString("0.0000000", CultureInfo.InvariantCulture);
        static string N1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        static string X(string s) => SecurityElement.Escape(s ?? "");
        const string Decl = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";

        static string Head(string uid, string type, string how, DateTime now, double staleSec)
            => $"<event version=\"2.0\" uid=\"{X(uid)}\" type=\"{X(type)}\" how=\"{how}\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(staleSec))}\">";

        static string Pt(LatLon p, double hae)
            => $"<point lat=\"{N7(p.Lat)}\" lon=\"{N7(p.Lon)}\" hae=\"{N1(hae)}\" ce=\"9999999\" le=\"9999999\"/>";

        /// <summary>A team member / vehicle / aircraft position report (or own position on the GNSS port).</summary>
        public static string Unit(string uid, string type, string callsign, string group, string role, LatLon p, double hae,
            double course, double speed, double staleSec, string remarks, DateTime now)
        {
            return Decl + Head(uid, type, "m-g", now, staleSec) + Pt(p, hae) +
                "<detail>" +
                $"<contact callsign=\"{X(callsign)}\"/>" +
                $"<__group name=\"{X(group)}\" role=\"{X(role)}\"/>" +
                $"<track course=\"{course.ToString("0", CultureInfo.InvariantCulture)}\" speed=\"{N1(speed)}\"/>" +
                "<takv device=\"TABTEST\" os=\"Arma 3\" platform=\"ARMATAK\" version=\"1.1.1.0\"/>" +
                $"<remarks>{X(remarks ?? "ARMATAK | TABTEST")}</remarks>" +
                "</detail></event>";
        }

        public static string Marker(string uid, string type, string callsign, LatLon p, int? colour, string remarks, double staleSec, DateTime now)
        {
            var sb = new StringBuilder(Decl);
            sb.Append(Head(uid, type, "h-g-i-g-o", now, staleSec)).Append(Pt(p, 0)).Append("<detail>");
            sb.Append($"<contact callsign=\"{X(callsign)}\"/>");
            if (colour.HasValue) sb.Append($"<color argb=\"{colour.Value.ToString(CultureInfo.InvariantCulture)}\"/>");
            sb.Append($"<remarks>{X(remarks ?? "")}</remarks>");
            sb.Append("</detail></event>");
            return sb.ToString();
        }

        public static string Ellipse(string uid, string label, LatLon c, double major, double minor, double angle, int? stroke, int? fill, double staleSec, DateTime now)
        {
            var sb = new StringBuilder(Decl);
            sb.Append(Head(uid, "u-d-c-e", "h-e", now, staleSec)).Append(Pt(c, 0)).Append("<detail>");
            sb.Append($"<shape><ellipse major=\"{N1(major)}\" minor=\"{N1(minor)}\" angle=\"{N1(angle)}\"/></shape>");
            sb.Append($"<contact callsign=\"{X(label)}\"/>");
            Colours(sb, stroke, fill);
            sb.Append("</detail></event>");
            return sb.ToString();
        }

        /// <summary>u-d-r (rectangle) or u-d-f (free line / closed polygon): corners as &lt;link point&gt;.</summary>
        public static string Shape(string uid, string type, string label, IList<LatLon> pts, int? stroke, int? fill, double staleSec, DateTime now)
        {
            var sb = new StringBuilder(Decl);
            sb.Append(Head(uid, type, "h-e", now, staleSec)).Append(Pt(pts[0], 0)).Append("<detail>");
            foreach (var p in pts) sb.Append($"<link point=\"{N7(p.Lat)},{N7(p.Lon)}\"/>");
            sb.Append($"<contact callsign=\"{X(label)}\"/>");
            Colours(sb, stroke, fill);
            sb.Append("</detail></event>");
            return sb.ToString();
        }

        /// <summary>
        /// Sensor point of interest (laser spot), exactly as ArmaTAK's DigitalPointerPayload builds it
        /// (src/cot/digital_pointer.rs + CursorOverTime::convert_to_xml): uid "&lt;aircraft uid&gt;.SPI1",
        /// type b-m-p-s-p-i, callsign "&lt;aircraft callsign&gt;.DP1", 7 s stale, linked p-p to the aircraft.
        /// ArmaTAK re-sends it every second while laserTarget is set and sends no delete: it goes stale.
        /// </summary>
        public static string Spi(string ownerUid, string ownerCallsign, LatLon p, double hae, DateTime now)
        {
            string cs = X(ownerCallsign + ".DP1");
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>" +
                $"<event type=\"b-m-p-s-p-i\" version=\"2.0\" how=\"m-g\" uid=\"{X(ownerUid)}.SPI1\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(7))}\">" +
                $"<point ce=\"9999999\" le=\"9999999\" hae=\"{hae.ToString("0.###", CultureInfo.InvariantCulture)}\" lat=\"{p.Lat.ToString("0.0000000", CultureInfo.InvariantCulture)}\" lon=\"{p.Lon.ToString("0.0000000", CultureInfo.InvariantCulture)}\" />" +
                "<detail>" +
                "<takv device=\"Samsung S24\" os=\"Arma 3\" platform=\"ARMATAK\" version=\"0.9.0.0\" />" +
                "<precisionlocation altsrc=\"DTED0\" />" +
                $"<link uid=\"{X(ownerUid)}\" type=\"a-f-G-U-C\" relation=\"p-p\" />" +
                "<hideLabel />" +
                $"<contact callsign=\"{cs}\" />" +
                $"<uid Droid=\"{cs}\"/>" +
                "</detail></event>";
        }

        static void Colours(StringBuilder sb, int? stroke, int? fill)
        {
            if (stroke.HasValue) sb.Append($"<strokeColor value=\"{stroke.Value.ToString(CultureInfo.InvariantCulture)}\"/>");
            if (fill.HasValue) sb.Append($"<fillColor value=\"{fill.Value.ToString(CultureInfo.InvariantCulture)}\"/>");
        }

        public static string Delete(string targetUid, string targetType, DateTime now)
            => Decl + Head(targetUid + ".delete." + now.Ticks.ToString(CultureInfo.InvariantCulture), "t-x-d-d", "m-g", now, 60) +
               "<point lat=\"0\" lon=\"0\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/>" +
               $"<detail><link uid=\"{X(targetUid)}\" relation=\"none\" type=\"{X(targetType ?? "a-u-G")}\"/><__forcedelete/></detail></event>";

        /// <summary>GeoChat in the ATAK layout (shown in TABTAK's Chat from v0.7).</summary>
        public static string Chat(string senderCallsign, string room, string text, LatLon p, DateTime now)
        {
            string senderUid = "TABTEST-" + Safe(senderCallsign);
            string msgId = Guid.NewGuid().ToString();
            string uid = $"GeoChat.{senderUid}.{room.Replace(' ', '_')}.{msgId}";
            return Decl + Head(uid, "b-t-f", "h-g-i-g-o", now, 86400) +
                $"<point lat=\"{N7(p.Lat)}\" lon=\"{N7(p.Lon)}\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/>" +
                "<detail>" +
                $"<__chat parent=\"RootContactGroup\" groupOwner=\"false\" messageId=\"{msgId}\" chatroom=\"{X(room)}\" id=\"{X(room)}\" senderCallsign=\"{X(senderCallsign)}\">" +
                $"<chatgrp uid0=\"{X(senderUid)}\" uid1=\"{X(room)}\" id=\"{X(room)}\"/></__chat>" +
                $"<link uid=\"{X(senderUid)}\" type=\"a-f-G-U-C\" relation=\"p-p\"/>" +
                $"<remarks source=\"BAO.F.ATAK.{X(senderUid)}\" to=\"{X(room)}\" time=\"{T(now)}\">{X(text)}</remarks>" +
                "</detail></event>";
        }

        static string Safe(string s) => new string((s ?? "").Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

        /// <summary>RMC + GGA, as ArmaTAK sends own position when Addon Options > EUD type is WinTAK.</summary>
        public static string Nmea(LatLon p, double alt, double courseDeg, double speedMs, DateTime now)
        {
            string hms = now.ToUniversalTime().ToString("HHmmss.ff", CultureInfo.InvariantCulture);
            string dmy = now.ToUniversalTime().ToString("ddMMyy", CultureInfo.InvariantCulture);
            string lat = Dm(Math.Abs(p.Lat), 2), lon = Dm(Math.Abs(p.Lon), 3);
            string ns = p.Lat >= 0 ? "N" : "S", ew = p.Lon >= 0 ? "E" : "W";
            string kn = (speedMs / 0.514444).ToString("0.0", CultureInfo.InvariantCulture);
            string crs = courseDeg.ToString("0.0", CultureInfo.InvariantCulture);
            string rmc = $"GPRMC,{hms},A,{lat},{ns},{lon},{ew},{kn},{crs},{dmy},,,A";
            string gga = $"GPGGA,{hms},{lat},{ns},{lon},{ew},1,08,1.0,{alt.ToString("0.0", CultureInfo.InvariantCulture)},M,0.0,M,,";
            return "$" + rmc + "*" + Cs(rmc) + "\r\n$" + gga + "*" + Cs(gga) + "\r\n";
        }

        static string Dm(double deg, int degDigits)
        {
            int d = (int)Math.Floor(deg);
            double m = (deg - d) * 60;
            if (m >= 59.99995) { d++; m = 0; }
            return d.ToString(new string('0', degDigits), CultureInfo.InvariantCulture) + m.ToString("00.0000", CultureInfo.InvariantCulture);
        }

        static string Cs(string s) { int c = 0; foreach (char ch in s) c ^= ch; return c.ToString("X2"); }

        /// <summary>Fills {now}, {stale}, {stale+N}, {lat}, {lon} and {@e,n} placeholders in a raw line.</summary>
        public static string Expand(string raw, DateTime now, LatLon origin)
        {
            var s = raw.Replace("{now}", T(now)).Replace("{stale}", T(now.AddSeconds(60)))
                .Replace("{lat}", N7(origin.Lat)).Replace("{lon}", N7(origin.Lon));
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\{stale\+(\d+(?:\.\d+)?)\}", m => T(now.AddSeconds(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))));
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\{@(-?\d+(?:\.\d+)?),(-?\d+(?:\.\d+)?)\}", m =>
            {
                var p = GeoMath.Offset(origin, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                return $"lat=\"{N7(p.Lat)}\" lon=\"{N7(p.Lon)}\"";
            });
            return s;
        }
    }
}
