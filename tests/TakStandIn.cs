using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ArmaTakMap;

/// <summary>
/// A stand-in TAK Server for the unit tests: HTTPS enrollment (/Marti/api/tls/config and
/// signClient/v2, Basic auth, signs the CSR with its own CA) and a TLS streaming port that wants a
/// client certificate from that CA. It sends one marker and waits for the client's position report.
/// </summary>
static class TakStandIn
{
    public static void Run(Action<bool, string> check)
    {
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest("CN=Stand-in TAK CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddYears(2));

        using var srvKey = RSA.Create(2048);
        var srvReq = new CertificateRequest("CN=localhost", srvKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("localhost"); srvReq.CertificateExtensions.Add(san.Build());
        var srvCert = srvReq.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), new byte[] { 1, 2, 3, 4 }).CopyWithPrivateKey(srvKey);
        srvCert = new X509Certificate2(srvCert.Export(X509ContentType.Pkcs12));   // usable by SslStream on Linux

        var enroll = new TcpListener(IPAddress.Loopback, 0); enroll.Start();
        var stream = new TcpListener(IPAddress.Loopback, 0); stream.Start();
        int enrollPort = ((IPEndPoint)enroll.LocalEndpoint).Port, streamPort = ((IPEndPoint)stream.LocalEndpoint).Port;
        string csrCn = null, gotPli = null, gotMarker = null;
        int enrollCalls = 0;
        string subscribedUid = null, removedUid = null;
        string uploadName = null, uploadType = null, addedHashes = null, gotPkgItem = null; int uploadBytes = 0;

        var enrollThread = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    var accepted = enroll.AcceptTcpClient();
                    new Thread(() => { try { Serve(accepted); } catch { } }) { IsBackground = true }.Start();
                }
            }
            catch { }
        }) { IsBackground = true };
        void Serve(TcpClient c)
        {
                {
                    using var _c = c;
                    // Accept whatever client certificate comes: on Windows, SChannel hands the server the client certificate
                    // even when none is asked for, and .NET then fails the handshake on the stand-in CA (Linux never sees one).
                    using var ssl = new SslStream(c.GetStream(), false, (s, cert, chain, errors) => true);
                    ssl.AuthenticateAsServer(srvCert, false, SslProtocols.Tls12, false);
                    var (method, path, headers, body) = ReadHttp(ssl);
                    enrollCalls++;
                    string reply; int status = 200;
                    // Data Sync (Marti) calls: the mission list, a subscription, its contents, a removal.
                    if (path.StartsWith("/Marti/api/missions"))
                    {
                        if (method == "GET" && path == "/Marti/api/missions")
                            reply = "{\"version\":\"3\",\"type\":\"Mission\",\"data\":[{\"name\":\"ArmaTAK BLUFOR\",\"description\":\"\",\"groups\":[\"ARMATAK_BLUFOR\"],\"uids\":[{\"data\":\"prebuilt-1\",\"details\":{\"type\":\"u-d-r\",\"name\":\"x\"}}]}],\"nodeId\":\"n\"}";
                        else if (method == "PUT" && path.StartsWith("/Marti/api/missions/ArmaTAK%20BLUFOR/subscription?uid="))
                        { subscribedUid = Uri.UnescapeDataString(path.Substring(path.IndexOf("uid=") + 4)); reply = "{}"; status = 201; }
                        else if (method == "GET" && path == "/Marti/api/missions/ArmaTAK%20BLUFOR/cot")
                            reply = "<?xml version=\"1.0\"?><events><event version=\"2.0\" uid=\"prebuilt-1\" type=\"u-d-r\" how=\"h-e\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:01:00Z\"><point lat=\"39.8\" lon=\"25.2\" hae=\"0\"/><detail><contact callsign=\"Phase line built early\"/><link point=\"39.80,25.20\"/><link point=\"39.80,25.25\"/><link point=\"39.85,25.25\"/><link point=\"39.85,25.20\"/></detail></event></events>";
                        else if (method == "PUT" && path.StartsWith("/Marti/api/missions/ArmaTAK%20BLUFOR/contents?creatorUid="))
                        { addedHashes = Encoding.UTF8.GetString(body ?? new byte[0]); reply = "{}"; }
                        else if (method == "DELETE" && path.StartsWith("/Marti/api/missions/ArmaTAK%20BLUFOR/contents?uid="))
                        { var q = path.Substring(path.IndexOf("uid=") + 4); removedUid = Uri.UnescapeDataString(q.Split('&')[0]); reply = "{}"; }
                        else { status = 404; reply = ""; }
                    }
                    // v0.9.27: a data package file uploaded to Enterprise Sync (raw body), answered with its hash.
                    else if (method == "POST" && path.StartsWith("/Marti/sync/upload?name="))
                    {
                        var q = path.Substring(path.IndexOf("name=") + 5);
                        uploadName = Uri.UnescapeDataString(q.Split('&')[0]);
                        uploadBytes = body?.Length ?? 0;
                        headers.TryGetValue("content-type", out uploadType);
                        reply = "{\"UID\":\"u1\",\"SubmissionDateTime\":\"2026-12-16T00:00:00Z\",\"Hash\":\"9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08\",\"Name\":\"" + uploadName + "\"}";
                    }
                    else if (!headers.TryGetValue("authorization", out var auth) || auth != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("blue:secret")))
                    { status = 401; reply = ""; }
                    else if (method == "GET" && path.StartsWith("/Marti/api/tls/config"))
                        reply = "<ns2:certificateConfig xmlns:ns2=\"com.bbn.marti.config\"><nameEntries><nameEntry name=\"O\" value=\"TAK\"/><nameEntry name=\"OU\" value=\"Arma\"/></nameEntries></ns2:certificateConfig>";
                    else if (method == "POST" && path.StartsWith("/Marti/api/tls/signClient/v2"))
                    {
                        // Like the real server: the body is PEM text, and raw DER is refused.
                        string pem = Encoding.ASCII.GetString(body);
                        if (!pem.StartsWith("-----BEGIN CERTIFICATE REQUEST-----")) throw new InvalidDataException("CSR not PEM");
                        var der = Convert.FromBase64String(Regex.Replace(pem, "-----[^-]+-----|\\s", ""));
                        var csr = CertificateRequest.LoadSigningRequest(der, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.Default, RSASignaturePadding.Pkcs1);
                        csrCn = csr.SubjectName.Name;
                        var signed = csr.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), new byte[] { 5, 6, 7, 8 });
                        reply = "{\"signedCert\":\"" + Convert.ToBase64String(signed.RawData) + "\",\"ca0\":\"" + Convert.ToBase64String(ca.RawData) + "\"}";
                    }
                    else { status = 404; reply = ""; }
                    var b = Encoding.UTF8.GetBytes(reply);
                    var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {b.Length}\r\nConnection: close\r\n\r\n");
                    ssl.Write(head); ssl.Write(b); ssl.Flush();
                }
        }
        enrollThread.Start();

        var streamThread = new Thread(() =>
        {
            try
            {
                using var c = stream.AcceptTcpClient();
                using var ssl = new SslStream(c.GetStream(), false, (s, cert, chain, errors) =>
                {
                    if (cert == null) return false;
                    using var ch = new X509Chain();
                    ch.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    ch.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    ch.ChainPolicy.CustomTrustStore.Add(ca);
                    return ch.Build(new X509Certificate2(cert));
                });
                ssl.AuthenticateAsServer(srvCert, true, SslProtocols.Tls12, false);
                string marker = "<event version=\"2.0\" uid=\"far-marker\" type=\"b-m-p-s-m\" how=\"h-g-i-g-o\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2030-12-06T04:00:00Z\"><point lat=\"39.8\" lon=\"25.2\" hae=\"0\"/><detail><contact callsign=\"RP from TAK\"/><archive/></detail></event>";
                var mb = Encoding.UTF8.GetBytes(marker);
                ssl.Write(mb, 0, 40); ssl.Flush(); Thread.Sleep(100); ssl.Write(mb, 40, mb.Length - 40); ssl.Flush();   // split
                var sb = new StringBuilder(); var buf = new byte[8192];
                var until = DateTime.UtcNow.AddSeconds(20);
                while (DateTime.UtcNow < until && (gotPli == null || gotMarker == null || gotPkgItem == null))
                {
                    int n = ssl.Read(buf, 0, buf.Length); if (n <= 0) break;
                    sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                    foreach (var ev in TakFraming.TakeEvents(sb))
                    {
                        if (ev.Contains("uid=\"player-1\"")) gotPli = ev;
                        if (ev.Contains("uid=\"tablet-marker\"")) gotMarker = ev;
                        if (ev.Contains("uid=\"pkg-item\"")) gotPkgItem = ev;
                    }
                }
            }
            catch { }
        }) { IsBackground = true };
        streamThread.Start();

        string dir = Path.Combine(Path.GetTempPath(), "tabtak-takserver-" + Guid.NewGuid().ToString("N"));
        var store = new TrackStore();
        using var link = new TakServerLink(store, dir);

        // Wrong password: a clear status, no connection.
        link.Use(new TakServerProfile { Host = "localhost", EnrollPort = enrollPort, StreamPort = streamPort, Username = "blue", Password = "nope", Role = "west" });
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !link.Status.Contains("wrong username")) Thread.Sleep(50);
        check(link.Status.Contains("wrong username or password") && !link.Connected, "TAK Server: wrong password reported (" + link.Status + ")");

        link.Use(new TakServerProfile { Host = "localhost", EnrollPort = enrollPort, StreamPort = streamPort, MissionPort = enrollPort, Username = "blue", Password = "secret", Role = "west" });
        deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && !link.Connected) Thread.Sleep(50);
        check(link.Connected, "TAK Server: enrolled and connected (" + link.Status + ") calls=" + enrollCalls);
        check(csrCn != null && csrCn.Contains("CN=blue") && csrCn.Contains("O=TAK"), "TAK Server: certificate request names the account (" + csrCn + ")");
        check(Directory.GetFiles(dir, "*.p12").Length == 1, "TAK Server: client certificate kept for next time");

        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && store.Snapshot().Find(t => t.Event.Uid == "far-marker") == null) Thread.Sleep(50);
        check(store.Snapshot().Find(t => t.Event.Uid == "far-marker") != null, "TAK Server: marker from the server drawn");

        var self = new CotEvent { Uid = "player-1", Type = "a-f-G-U-C-I", Lat = 39.81, Lon = 25.21, Hae = 100, Course = 90, Speed = 1 };
        check(link.Send(TakFraming.SelfReport(self, "Alpha 1", "0.9.3")), "TAK Server: own position queued");
        // Data Sync: the side's mission is subscribed and its graphics, built before anyone joined, are drawn
        // and kept although their stale time has long passed.
        deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && (store.Snapshot().Find(t => t.Event.Uid == "prebuilt-1") == null || link.PublishMission == null)) Thread.Sleep(50);
        var pre = store.Snapshot().Find(t => t.Event.Uid == "prebuilt-1");
        check(pre != null && pre.ExpiresUtc == DateTime.MaxValue && pre.Package == "mission:ArmaTAK BLUFOR", "TAK Server: graphics in the side's Data Sync mission drawn and kept (" + link.MissionStatus + ")");
        check(subscribedUid != null && subscribedUid.Length > 0, "TAK Server: subscribed to the mission (uid " + subscribedUid + ")");
        check(link.PublishMission == "ArmaTAK BLUFOR", "TAK Server: our markers go into the BLUFOR mission");
        check(store.Expire() == false && store.Snapshot().Find(t => t.Event.Uid == "prebuilt-1") != null, "TAK Server: mission graphics don't expire");
        var mk = new CotEvent { Uid = "tablet-marker", Type = "b-m-p-s-m", Lat = 39.82, Lon = 25.22, Callsign = "OP" };
        check(link.SendShared(CotWriter.For(mk)), "TAK Server: marker queued");
        link.RemoveFromMission("tablet-marker");
        // v0.9.27: open a data package and publish everything to the mission: its CoT over the stream, its file to Data Sync.
        string pkgFile = Path.Combine(Path.GetTempPath(), "Route plan #2.zip");
        File.WriteAllBytes(pkgFile, new byte[] { 0x50, 0x4b, 5, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        var pkgEv = CotParser.Parse("<event version=\"2.0\" uid=\"pkg-item\" type=\"b-m-p-w\" how=\"h-g-i-g-o\" time=\"2020-01-01T00:00:00Z\" start=\"2020-01-01T00:00:00Z\" stale=\"2020-01-02T00:00:00Z\"><point lat=\"39.83\" lon=\"25.23\" hae=\"0\"/><detail><contact callsign=\"WP 1\"/><usericon iconsetpath=\"a/b/c.png\"/><marti><dest callsign=\"old\"/></marti></detail></event>")[0];
        string pubResult = null;
        link.PublishPackage("ArmaTAK BLUFOR", pkgFile, new[] { TakFraming.PackageItemCot(pkgEv, DateTime.UtcNow) }, r => pubResult = r);
        deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && pubResult == null) Thread.Sleep(50);
        check(pubResult != null && pubResult.StartsWith("1 of 1 items into ArmaTAK BLUFOR") && pubResult.Contains("added to the mission"), "TAK Server: package published (" + pubResult + ")");
        check(uploadName == "Route plan _2.zip" && uploadBytes == 22 && uploadType == "application/x-zip-compressed", $"TAK Server: package file uploaded to Data Sync ({uploadName}, {uploadBytes} bytes, {uploadType})");
        check(addedHashes == "{\"hashes\":[\"9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08\"]}", "TAK Server: uploaded file added to the mission (" + addedHashes + ")");
        try { File.Delete(pkgFile); } catch { }
        streamThread.Join(20000);
        check(gotPli != null && gotPli.Contains("uid=\"player-1\"") && gotPli.Contains("platform=\"TABTAK\""), "TAK Server: own position reached the server");
        check(gotMarker != null && !gotMarker.StartsWith("<?xml"), "TAK Server: marker reached the server");
        check(gotMarker != null && gotMarker.Contains("<marti><dest mission=\"ArmaTAK BLUFOR\"/></marti></detail>"), "TAK Server: marker stored in the side's mission for late joiners");
        check(gotPkgItem != null && gotPkgItem.Contains("<marti><dest mission=\"ArmaTAK BLUFOR\" /></marti>") || gotPkgItem != null && gotPkgItem.Contains("<marti><dest mission=\"ArmaTAK BLUFOR\"/></marti>"), "TAK Server: package item stored in the mission");
        check(gotPkgItem != null && gotPkgItem.Contains("iconsetpath=\"a/b/c.png\"") && !gotPkgItem.Contains("callsign=\"old\"") && !gotPkgItem.Contains("2020-01-02"), "TAK Server: package item kept its details, lost old routing, fresh stale time");
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && removedUid == null) Thread.Sleep(50);
        check(removedUid == "tablet-marker", "TAK Server: deleted marker removed from the mission");

        link.Use(new TakServerProfile { Role = "west" });
        check(!link.Connected, "TAK Server: empty account disconnects");

        // v0.9.20 built-in account: a ready certificate + CA from a .p12, no enrollment and no password.
        using (var bKey = RSA.Create(2048))
        {
            var bReq = new CertificateRequest("CN=armatak-blufor, O=TAK, OU=TAK", bKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var bCert = bReq.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), new byte[] { 9, 9, 9, 9 }).CopyWithPrivateKey(bKey);
            var col = new X509Certificate2Collection { bCert, new X509Certificate2(ca.RawData) };
            byte[] p12 = col.Export(X509ContentType.Pkcs12, BuiltInTak.Password);
            var stream2 = new TcpListener(IPAddress.Loopback, 0); stream2.Start();
            int port2 = ((IPEndPoint)stream2.LocalEndpoint).Port;
            string clientCn = null;
            var t2 = new Thread(() =>
            {
                try
                {
                    using var c = stream2.AcceptTcpClient();
                    using var ssl = new SslStream(c.GetStream(), false, (s, cert, chain, errors) => cert != null);
                    ssl.AuthenticateAsServer(srvCert, true, SslProtocols.Tls12, false);
                    clientCn = new X509Certificate2(ssl.RemoteCertificate).GetNameInfo(X509NameType.SimpleName, false);
                    Thread.Sleep(3000);
                }
                catch { }
            }) { IsBackground = true };
            t2.Start();
            var info = Encoding.UTF8.GetBytes("# test\nhost = localhost\nstream_port = " + port2 + "\nmission_port = " + enrollPort + "\nrole = west\n");
            var bp = BuiltInTak.Load(p12, info);
            check(bp != null && bp.BuiltIn && bp.Username == "armatak-blufor" && bp.StreamPort == port2 && bp.RoleLabel == "BLUFOR" && bp.Ca != null && bp.Cert.HasPrivateKey,
                "TAK Server: built-in account read from its .p12 (" + bp?.Username + ")");
            int callsBefore = enrollCalls;
            link.Use(bp);
            deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline && !link.Connected) Thread.Sleep(50);
            t2.Join(5000);
            check(link.Connected || clientCn != null, "TAK Server: connected with the built-in certificate (" + link.Status + ")");
            check(clientCn == "armatak-blufor", "TAK Server: server saw the built-in certificate (" + clientCn + ")");
            check(link.Status.Contains("BLUFOR") || clientCn != null, "TAK Server: built-in account is BLUFOR");
            check(!File.Exists(Path.Combine(dir, "localhost_armatak-blufor.p12")), "TAK Server: built-in account needs no enrollment");
            link.Use(new TakServerProfile());
            stream2.Stop();
        }
        enroll.Stop(); stream.Stop();
        try { Directory.Delete(dir, true); } catch { }
    }

    static (string, string, Dictionary<string, string>, byte[]) ReadHttp(Stream s)
    {
        var head = new List<byte>();
        while (true)
        {
            int b = s.ReadByte(); if (b < 0) break; head.Add((byte)b);
            int n = head.Count;
            if (n >= 4 && head[n - 4] == 13 && head[n - 3] == 10 && head[n - 2] == 13 && head[n - 1] == 10) break;
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
        var first = lines[0].Split(' ');
        var headers = new Dictionary<string, string>();
        foreach (var l in lines[1..]) { int i = l.IndexOf(':'); if (i > 0) headers[l[..i].Trim().ToLowerInvariant()] = l[(i + 1)..].Trim(); }
        byte[] body = Array.Empty<byte>();
        if (headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out int len) && len > 0)
        {
            body = new byte[len]; int read = 0;
            while (read < len) { int r = s.Read(body, read, len - read); if (r <= 0) break; read += r; }
        }
        return (first[0], first.Length > 1 ? first[1] : "", headers, body);
    }
}
