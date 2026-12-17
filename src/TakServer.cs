using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// The TAK Server account ArmaTAK hands this player for their Arma side or Zeus slot
    /// (CoT type y-a-t-s, &lt;__takserver host enrollPort streamPort username password role/&gt;).
    /// An empty host means: disconnect.
    /// </summary>
    public class TakServerProfile
    {
        public string Host = "", Username = "", Password = "", Role = "";
        public int EnrollPort = 8446, StreamPort = 8089, MissionPort = 8443;
        /// <summary>A ready client certificate and the server's CA (the built-in account): no enrollment, no password.</summary>
        public X509Certificate2 Cert, Ca;
        public bool BuiltIn;

        public bool IsEmpty => string.IsNullOrEmpty(Host) || string.IsNullOrEmpty(Username);
        public string Key => $"{Host}|{EnrollPort}|{StreamPort}|{Username}|{Password}|{Cert?.Thumbprint}";

        public static TakServerProfile FromEvent(CotEvent ev)
        {
            var el = ev.Detail?.Element("__takserver");
            if (el == null) return null;
            string A(string n) => (string)el.Attribute(n) ?? "";
            int P(string n, int d) => int.TryParse(A(n), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0 && v < 65536 ? v : d;
            return new TakServerProfile
            {
                Host = A("host").Trim(), Username = A("username").Trim(), Password = A("password"), Role = A("role"),
                EnrollPort = P("enrollPort", 8446), StreamPort = P("streamPort", 8089), MissionPort = P("missionPort", 8443),
            };
        }

        /// <summary>
        /// Which account to use. In Arma (ArmaTAK feeds our position) the account ArmaTAK hands out for the slot wins,
        /// even an empty one ("no account for your slot"), so a player on another side never ends up on BLUFOR's
        /// picture. Then the one typed in, then the built-in one: outside Arma ("outside"), or also in Arma when
        /// ArmaTAK hands out nothing at all ("always"). <paramref name="armaFresh"/>: ArmaTAK's last account is recent.
        /// </summary>
        public static TakServerProfile Choose(bool linkOn, TakServerProfile arma, bool armaFresh, bool inArma,
            TakServerProfile manual, TakServerProfile builtIn, string builtInMode)
        {
            var none = new TakServerProfile();
            if (!linkOn) return none;
            bool armaApplies = arma != null && (inArma || armaFresh);
            if (armaApplies && !arma.IsEmpty) return arma;
            if (manual != null && !manual.IsEmpty) return manual;
            bool builtInOk = builtIn != null && !builtIn.IsEmpty && builtInMode != "off"
                && (builtInMode == "always" ? !armaApplies : !inArma);
            if (builtInOk) return builtIn;
            return armaApplies ? arma : none;
        }

        public string RoleLabel => Role switch
        {
            "zeus" => "Zeus",
            "west" => "BLUFOR",
            "east" => "OPFOR",
            "guer" => "Independent",
            "civ" => "Civilian",
            _ => Role,
        };
    }

    /// <summary>
    /// Connection to a TAK Server with the account ArmaTAK gave us: enrolls for a client certificate
    /// (/Marti/api/tls/signClient/v2, kept per server and user), then streams CoT over TLS. What the
    /// server sends goes into the track store; markers, drawings, deletes, chat and our own position go
    /// to the server, which then shares them with Arma (ArmaTAK's TAK Server sync) and other users.
    /// </summary>
    public class TakServerLink : IDisposable
    {
        public volatile string Status = "Not connected";
        public volatile bool Connected;
        public TakServerProfile Profile { get; private set; }
        public long Received, Sent;
        /// <summary>Data Sync missions this account can see (each side sees only its own), and the one our markers go into.</summary>
        public volatile string[] Missions = new string[0];
        public volatile string PublishMission;
        public volatile string MissionStatus = "";
        /// <summary>The uid we report our position with (subscriptions are tied to it).</summary>
        public Func<string> ClientUid = () => "TABTAK-" + Environment.MachineName;
        X509Certificate2 _client, _ca;
        readonly AutoResetEvent _missionPoke = new AutoResetEvent(false);
        readonly HashSet<string> _subscribed = new HashSet<string>();

        readonly TrackStore _store;
        readonly string _certDir;
        readonly BlockingCollection<string> _outbox = new BlockingCollection<string>(new ConcurrentQueue<string>(), 512);
        Thread _thread;
        volatile bool _running;
        Stream _stream;
        TcpClient _tcp;

        public TakServerLink(TrackStore store, string certDir)
        {
            _store = store;
            _certDir = certDir;
        }

        /// <summary>Uses this account: reconnects if it differs from the current one; an empty one disconnects.</summary>
        public void Use(TakServerProfile p)
        {
            if (p == null) return;
            if (Profile != null && p.Key == Profile.Key && (_running || p.IsEmpty)) return;
            Stop();
            Profile = p;
            if (p.IsEmpty) { Status = string.IsNullOrEmpty(p.Role) ? "Not connected" : "Not connected (no account for this slot)"; return; }
            _running = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "takserver" };
            _thread.Start();
        }

        /// <summary>Queues CoT for the server. False if not connected (the caller sends it to ArmaTAK instead).</summary>
        public bool Send(string xml)
        {
            if (!Connected || string.IsNullOrEmpty(xml)) return false;
            // The server takes events one after another: drop the XML declaration.
            xml = Regex.Replace(xml, @"^\s*<\?xml[^>]*\?>", "");
            return _outbox.TryAdd(xml);
        }

        public void Stop()
        {
            _running = false;
            Connected = false;
            try { _stream?.Dispose(); } catch { }
            try { _tcp?.Close(); } catch { }
            _thread?.Join(2000);
            _thread = null;
            while (_outbox.TryTake(out _)) { }
            _missionPoke.Set();
            Missions = new string[0]; PublishMission = null; MissionStatus = "";
            Status = "Not connected";
        }

        public void Dispose() => Stop();

        void Run()
        {
            int backoff = 2;
            while (_running)
            {
                var p = Profile;
                try
                {
                    var (client, ca) = LoadOrEnroll(p);
                    _client = client; _ca = ca;
                    Status = $"Connecting to {p.Host}:{p.StreamPort}…";
                    _tcp = new TcpClient();
                    var connect = _tcp.BeginConnect(p.Host, p.StreamPort, null, null);
                    if (!connect.AsyncWaitHandle.WaitOne(10000)) throw new IOException("timed out connecting");
                    _tcp.EndConnect(connect);
                    var ssl = new SslStream(_tcp.GetStream(), false, (s, cert, chain, errors) => ServerTrusted(cert, ca));
                    ssl.AuthenticateAsClient(p.Host, new X509CertificateCollection { client }, SslProtocols.Tls12, false);
                    _stream = ssl;
                    Connected = true;
                    backoff = 2;
                    Status = $"Connected to {p.Host} as {p.Username} ({p.RoleLabel})";
                    var writer = new Thread(() => WriteLoop(ssl)) { IsBackground = true, Name = "takserver-w" };
                    writer.Start();
                    lock (_subscribed) _subscribed.Clear();
                    var missions = new Thread(() => MissionLoop(p)) { IsBackground = true, Name = "takserver-m" };
                    missions.Start();
                    ReadLoop(ssl);
                }
                catch (Exception ex)
                {
                    if (!_running) break;
                    Status = $"TAK Server {p.Host}: {ex.Message} (retrying in {backoff} s)";
                }
                Connected = false;
                try { _stream?.Dispose(); } catch { }
                try { _tcp?.Close(); } catch { }
                for (int i = 0; i < backoff * 10 && _running; i++) Thread.Sleep(100);
                backoff = Math.Min(backoff * 2, 60);
            }
        }

        void ReadLoop(Stream s)
        {
            var buf = new byte[16384];
            var bytes = new List<byte>();
            var text = new StringBuilder();
            while (_running)
            {
                int n = s.Read(buf, 0, buf.Length);
                if (n <= 0) throw new IOException("the server closed the connection");
                bytes.AddRange(buf.Take(n));
                // Keep a multi-byte character split across reads whole.
                int valid = Utf8Prefix(bytes);
                text.Append(Encoding.UTF8.GetString(bytes.GetRange(0, valid).ToArray()));
                bytes.RemoveRange(0, valid);
                foreach (var xml in TakFraming.TakeEvents(text))
                    foreach (var ev in CotParser.Parse(xml))
                    {
                        if (ev.Type == "t-x-c-t" || ev.Type == "t-x-c-t-r") continue;   // pings
                        if (ev.Type.StartsWith("t-x-m-")) { _missionPoke.Set(); continue; } // a Data Sync mission changed
                        if (ev.Type.StartsWith("y-a-")) continue;                        // ArmaTAK-private, never from a server
                        Interlocked.Increment(ref Received);
                        _store.Apply(ev, FeedRole.Team);
                    }
            }
        }

        void WriteLoop(Stream s)
        {
            var lastPing = DateTime.UtcNow;
            while (_running && Connected)
            {
                string xml;
                if (!_outbox.TryTake(out xml, 1000))
                {
                    if ((DateTime.UtcNow - lastPing).TotalSeconds < 15) continue;
                    xml = TakFraming.Ping(Profile.Username);
                    lastPing = DateTime.UtcNow;
                }
                try
                {
                    var b = Encoding.UTF8.GetBytes(xml);
                    s.Write(b, 0, b.Length);
                    s.Flush();
                    Interlocked.Increment(ref Sent);
                }
                catch { Connected = false; try { _tcp?.Close(); } catch { } return; }
            }
        }

        static int Utf8Prefix(List<byte> b)
        {
            int end = b.Count;
            // Step back over an incomplete trailing sequence (at most 3 bytes).
            for (int back = 1; back <= Math.Min(3, end); back++)
            {
                byte c = b[end - back];
                if ((c & 0xC0) == 0x80) continue;                 // continuation byte
                int need = (c & 0xE0) == 0xC0 ? 2 : (c & 0xF0) == 0xE0 ? 3 : (c & 0xF8) == 0xF0 ? 4 : 1;
                return need > back ? end - back : end;
            }
            return end;
        }


        /// <summary>
        /// Data Sync: every 30 s (and when the server says a mission changed) lists the missions this
        /// account can see, subscribes to each, and loads what is in them, so graphics built before a
        /// session show up for everyone who joins later. They stay until removed from the mission.
        /// </summary>
        void MissionLoop(TakServerProfile p)
        {
            string baseUrl = $"https://{p.Host}:{p.MissionPort}/Marti/api";
            while (_running && Connected && Profile == p)
            {
                try
                {
                    var names = TakFraming.MissionNames(Marti("GET", baseUrl + "/missions", null));
                    Missions = names.ToArray();
                    PublishMission = TakFraming.PickMission(names, p.Role, p.RoleLabel);
                    int items = 0;
                    foreach (var name in names)
                    {
                        string esc = Uri.EscapeDataString(name);
                        bool isNew;
                        lock (_subscribed) isNew = _subscribed.Add(name);
                        if (isNew) Marti("PUT", baseUrl + "/missions/" + esc + "/subscription?uid=" + Uri.EscapeDataString(ClientUid()), null);
                        var events = CotParser.Parse(Marti("GET", baseUrl + "/missions/" + esc + "/cot", null))
                            .Where(e => !e.Type.StartsWith("y-a-") && !e.IsChat && !e.IsDelete).ToList();
                        _store.ApplyMission(name, events);
                        items += events.Count;
                    }
                    lock (_subscribed)
                        foreach (var gone in _subscribed.Where(n => !names.Contains(n)).ToList()) { _subscribed.Remove(gone); _store.ApplyMission(gone, new CotEvent[0]); }
                    MissionStatus = names.Count == 0 ? "No Data Sync missions for this account."
                        : $"Data Sync: {string.Join(", ", names)} ({items} items)" + (PublishMission != null ? $"; your markers go into {PublishMission}" : "");
                }
                catch (Exception ex) { MissionStatus = "Data Sync: " + ex.Message; }
                _missionPoke.WaitOne(30000);
            }
        }

        /// <summary>Removes a marker or shape from the mission it went into (the live delete goes over the stream).</summary>
        public void RemoveFromMission(string uid)
        {
            var p = Profile; string m = PublishMission;
            if (!Connected || p == null || m == null || string.IsNullOrEmpty(uid)) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Marti("DELETE", $"https://{p.Host}:{p.MissionPort}/Marti/api/missions/{Uri.EscapeDataString(m)}/contents?uid={Uri.EscapeDataString(uid)}&creatorUid={Uri.EscapeDataString(ClientUid())}", null); }
                catch { }
            });
        }

        /// <summary>
        /// v0.9.27 (Rob: "open it and then immediately publish everything to the mission data sync"): puts every item
        /// of an imported data package into a Data Sync mission (each event over the stream with &lt;marti&gt;&lt;dest
        /// mission&gt;, as markers go), then uploads the package file itself and adds it to the mission's files, so
        /// ATAK/WinTAK users subscribed to it get the whole package. Runs in the background; done gets a one-line result.
        /// </summary>
        public void PublishPackage(string mission, string file, IList<string> cot, Action<string> done)
        {
            var p = Profile;
            if (!Connected || p == null || string.IsNullOrEmpty(mission)) { done?.Invoke("Not connected to a TAK Server: nothing was published."); return; }
            var th = new Thread(() =>
            {
                int sent = 0;
                foreach (var xml in cot)
                {
                    string x = TakFraming.ToMission(xml, mission);
                    var until = DateTime.UtcNow.AddSeconds(30);
                    while (!Send(x) && Connected && DateTime.UtcNow < until) Thread.Sleep(50);   // outbox full: wait for the stream
                    if (!Connected) break;
                    sent++;
                }
                string result = $"{sent} of {cot.Count} items into {mission}";
                if (sent < cot.Count) result += " (the link dropped)";
                if (file != null && File.Exists(file) && Connected)
                {
                    try
                    {
                        string name = TakFraming.UploadName(Path.GetFileName(file));
                        string baseUrl = $"https://{p.Host}:{p.MissionPort}/Marti";
                        string json = MartiBytes("POST", baseUrl + "/sync/upload?name=" + Uri.EscapeDataString(name) + "&creatorUid=" + Uri.EscapeDataString(ClientUid()),
                            File.ReadAllBytes(file), TakFraming.UploadMime(file));
                        string hash = TakFraming.JsonString(json, "Hash") ?? throw new IOException("the server gave no hash for the file");
                        Marti("PUT", baseUrl + "/api/missions/" + Uri.EscapeDataString(mission) + "/contents?creatorUid=" + Uri.EscapeDataString(ClientUid()),
                            "{\"hashes\":[\"" + hash + "\"]}");
                        result += $", and the file {name} added to the mission";
                    }
                    catch (Exception ex) { result += $"; the file could not be added ({ex.Message})"; }
                }
                _missionPoke.Set();
                done?.Invoke(result + ".");
            }) { IsBackground = true, Name = "takserver-publish" };
            th.Start();
        }

        /// <summary>Queues a marker or shape; while a mission is picked it is also stored in it (late joiners get it).</summary>
        public bool SendShared(string xml) => Send(PublishMission == null ? xml : TakFraming.ToMission(xml, PublishMission));

        string Marti(string method, string url, string body) =>
            MartiBytes(method, url, body == null ? null : Encoding.UTF8.GetBytes(body), "application/json");

        string MartiBytes(string method, string url, byte[] body, string contentType)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 15000;
            req.KeepAlive = false;
            req.Accept = "application/json, application/xml";
            var ca = _ca;
            req.ServerCertificateValidationCallback = (s, c, ch, e) => ServerTrusted(c, ca);
            if (_client != null) req.ClientCertificates.Add(_client);
            byte[] b = body ?? new byte[0];
            if (body != null && body.Length > (1 << 20)) req.Timeout = 300000;   // big package upload
            if (method != "GET") { req.ContentType = contentType; req.ContentLength = b.Length; using (var w = req.GetRequestStream()) w.Write(b, 0, b.Length); }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return r.ReadToEnd();
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse hr)
            {
                throw new IOException($"{method} {new Uri(url).AbsolutePath} failed ({(int)hr.StatusCode} {hr.StatusDescription})");
            }
        }

        static bool ServerTrusted(X509Certificate cert, X509Certificate2 ca)
        {
            if (cert == null || ca == null) return false;
            using (var chain = new X509Chain())
            {
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
                chain.ChainPolicy.ExtraStore.Add(ca);
                var c2 = new X509Certificate2(cert);
                if (!chain.Build(c2)) return false;
                // The chain must end at the server's own CA from enrollment.
                return chain.ChainElements.Cast<X509ChainElement>().Any(e => e.Certificate.Thumbprint == ca.Thumbprint);
            }
        }

        string CertPath(TakServerProfile p, string ext)
        {
            string safe = Regex.Replace($"{p.Host}_{p.Username}", @"[^A-Za-z0-9._-]", "_");
            return Path.Combine(_certDir, safe + ext);
        }

        (X509Certificate2, X509Certificate2) LoadOrEnroll(TakServerProfile p)
        {
            if (p.Cert != null && p.Ca != null)
            {
                if (p.Cert.NotAfter < DateTime.Now) throw new IOException($"the built-in certificate ran out on {p.Cert.NotAfter:yyyy-MM-dd}");
                return (p.Cert, p.Ca);
            }
            Directory.CreateDirectory(_certDir);
            string pfx = CertPath(p, ".p12"), caPath = CertPath(p, "-ca.cer");
            if (File.Exists(pfx) && File.Exists(caPath))
            {
                try
                {
                    var c = new X509Certificate2(pfx, "", X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                    if (c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(1)) return (c, new X509Certificate2(caPath));
                }
                catch { }
            }
            Status = $"Enrolling with {p.Host} as {p.Username}…";
            var (cert, ca) = Enroll(p);
            File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pkcs12, ""));
            File.WriteAllBytes(caPath, ca.Export(X509ContentType.Cert));
            return (new X509Certificate2(pfx, "", X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable), ca);
        }

        /// <summary>TAK Server client certificate enrollment, as ATAK does it.</summary>
        static (X509Certificate2, X509Certificate2) Enroll(TakServerProfile p)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string auth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(p.Username + ":" + p.Password));
            string baseUrl = $"https://{p.Host}:{p.EnrollPort}";

            // The enrollment port shows the server's own CA, which we only learn from the answer, so this
            // first contact can't be checked. The certificate we get back pins the CA for streaming.
            string config = Http("GET", baseUrl + "/Marti/api/tls/config", auth, null, null);
            string path = TakFraming.Tag(config, "enrollPath") ?? "/Marti/api/tls/signClient/v2";
            var names = TakFraming.NameEntries(config);

            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest(TakFraming.CsrSubject(p.Username, names), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                // TAK Server reads the request as base64 PEM text: raw DER gets a 500 (seen on 5.8, 7 Dec 2026).
                byte[] csr = Encoding.ASCII.GetBytes(TakFraming.CsrPem(req.CreateSigningRequest()));
                string uid = "TABTAK-" + Environment.MachineName;
                string json = Http("POST", baseUrl + path + "?clientUid=" + Uri.EscapeDataString(uid) + "&version=TABTAK", auth,
                    "application/pkcs10", csr);
                string signed = TakFraming.JsonString(json, "signedCert") ?? throw new IOException("no signed certificate in the answer");
                string caText = TakFraming.JsonString(json, "ca0") ?? throw new IOException("no CA in the answer");
                var cert = new X509Certificate2(TakFraming.Der(signed));
                var withKey = cert.CopyWithPrivateKey(rsa);
                return (withKey, new X509Certificate2(TakFraming.Der(caText)));
            }
        }


        static string Http(string method, string url, string auth, string contentType, byte[] body)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 15000;
            req.KeepAlive = false;
            req.Headers["Authorization"] = auth;
            req.Accept = "application/json, application/xml";
            req.ServerCertificateValidationCallback = (s, c, ch, e) => true;
            if (body != null)
            {
                req.ContentType = contentType;
                req.ContentLength = body.Length;
                using (var w = req.GetRequestStream()) w.Write(body, 0, body.Length);
            }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return r.ReadToEnd();
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse hr)
            {
                throw new IOException(hr.StatusCode == HttpStatusCode.Unauthorized
                    ? "wrong username or password" : $"enrollment failed ({(int)hr.StatusCode} {hr.StatusDescription})");
            }
        }
    }

    /// <summary>
    /// The BLUFOR TAK Server account built into TABTAK (v0.9.20, Rob: "so guys can use TABTAK to plan without having
    /// to join the Arma server"). A client certificate with its key and the server's CA (tabtak-tak.p12, password
    /// "tabtak") plus where the server is (tabtak-tak.txt: host, stream_port, mission_port, role). The username is
    /// the certificate's CN. Files with those names beside TABTAK.exe replace the built-in ones, so a new or
    /// revoked certificate needs no new release.
    /// </summary>
    public static class BuiltInTak
    {
        public const string P12Name = "tabtak-tak.p12", InfoName = "tabtak-tak.txt", CaName = "tabtak-tak-ca.cer", Password = "tabtak";
        static TakServerProfile _profile;
        static bool _loaded;
        static readonly object _lock = new object();
        public static string Source { get; private set; } = "";

        public static TakServerProfile Get()
        {
            lock (_lock)
            {
                if (_loaded) return _profile;
                _loaded = true;
                try { _profile = Load(Read(P12Name), Read(InfoName), Read(CaName)); }
                catch (Exception ex) { _profile = null; Source = "unreadable: " + ex.Message; }
                return _profile;
            }
        }

        static byte[] Read(string name)
        {
            string file = Path.Combine(Settings.ExeDir ?? "", name);
            if (File.Exists(file)) { Source = name == P12Name ? file : Source; return File.ReadAllBytes(file); }
            using (var s = typeof(BuiltInTak).Assembly.GetManifestResourceStream("ArmaTakMap." + name))
            {
                if (s == null) return null;
                if (name == P12Name) Source = "built in";
                var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
            }
        }

        /// <summary>
        /// Builds the profile from the .p12 and the info text (null if either is missing). The server CA comes from
        /// the .p12, else from <paramref name="caCer"/> (Mono drops the CA when it reads a .p12).
        /// </summary>
        public static TakServerProfile Load(byte[] p12, byte[] info, byte[] caCer = null)
        {
            if (p12 == null || info == null) { if (p12 == null) Source = "none"; return null; }
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in Encoding.UTF8.GetString(info).Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                int eq = t.IndexOf('=');
                if (eq > 0) kv[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Trim();
            }
            string V(string k, string d) => kv.TryGetValue(k, out var v) && v.Length > 0 ? v : d;
            int P(string k, int d) => int.TryParse(V(k, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0 && v < 65536 ? v : d;

            // UserKeySet, not EphemeralKeySet: Windows TLS (SChannel) cannot sign with an ephemeral key.
            var all = new X509Certificate2Collection();
            all.Import(p12, Password, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
            var leaf = all.Cast<X509Certificate2>().FirstOrDefault(c => c.HasPrivateKey);
            if (leaf == null) throw new IOException("no certificate with a key in " + P12Name);
            var ca = all.Cast<X509Certificate2>().FirstOrDefault(c => !c.HasPrivateKey && c.Subject == leaf.Issuer)
                     ?? all.Cast<X509Certificate2>().FirstOrDefault(c => !c.HasPrivateKey);
            if (ca == null && caCer != null) ca = new X509Certificate2(TakFraming.Der(Encoding.ASCII.GetString(caCer).Contains("-----BEGIN") ? Encoding.ASCII.GetString(caCer) : Convert.ToBase64String(caCer)));
            if (ca == null) throw new IOException("no server CA in " + P12Name + " or " + CaName);
            return new TakServerProfile
            {
                Host = V("host", ""), Username = leaf.GetNameInfo(X509NameType.SimpleName, false),
                StreamPort = P("stream_port", 8089), MissionPort = P("mission_port", 8443), EnrollPort = P("enroll_port", 8446),
                Role = V("role", "west"), Cert = leaf, Ca = ca, BuiltIn = true,
            };
        }

        public static string Describe()
        {
            var p = Get();
            return p == null ? "No built-in TAK Server account (" + Source + ")."
                : $"Built-in account {p.Username} ({p.RoleLabel}) on {p.Host}, certificate valid to {p.Cert.NotAfter:yyyy-MM-dd} ({Source}).";
        }
    }

    /// <summary>Small helpers for the TAK Server link, kept apart so the unit tests can reach them.</summary>
    public static class TakFraming
    {
        /// <summary>Mission names from GET /Marti/api/missions ({"data":[{"name":...},...]}).</summary>
        public static List<string> MissionNames(string json)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(json)) return list;
            int data = json.IndexOf("\"data\"", StringComparison.Ordinal);
            if (data < 0) return list;
            // Top-level objects of the data array: take each object's first "name" at depth 1.
            int depth = 0; bool inStr = false;
            for (int i = json.IndexOf('[', data); i >= 0 && i < json.Length; i++)
            {
                char c = json[i];
                if (inStr) { if (c == '\\') i++; else if (c == '"') inStr = false; continue; }
                if (c == '"')
                {
                    if (depth == 2 && string.CompareOrdinal(json, i, "\"name\"", 0, 6) == 0)
                    {
                        string v = JsonString(json.Substring(i, Math.Min(4096, json.Length - i)), "name");
                        if (!string.IsNullOrEmpty(v) && !list.Contains(v)) list.Add(v);
                    }
                    inStr = true; continue;
                }
                if (c == '[' || c == '{') depth++;
                else if (c == ']' || c == '}') { depth--; if (depth == 0) break; }
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        /// <summary>
        /// Which mission our markers go into: the one named for our side (BLUFOR, OPFOR, Zeus...), else the only one
        /// there is. Zeus only ever writes into a mission named for Zeus, never into a side's.
        /// </summary>
        public static string PickMission(IList<string> names, string role, string roleLabel)
        {
            if (names == null || names.Count == 0) return null;
            string label = string.IsNullOrEmpty(roleLabel) ? role : roleLabel;
            if (!string.IsNullOrEmpty(label))
            {
                var m = names.FirstOrDefault(n => n.IndexOf(label, StringComparison.OrdinalIgnoreCase) >= 0);
                if (m != null) return m;
            }
            if (role == "zeus") return null;
            return names.Count == 1 ? names[0] : null;
        }

        /// <summary>
        /// Missions a data package can be published to (v0.9.27): the one our markers go into first, then the others
        /// this account can see. Zeus only ever writes into missions named for Zeus, never into a side's.
        /// </summary>
        public static List<string> PublishTargets(IList<string> names, string role, string roleLabel)
        {
            var list = new List<string>();
            if (names == null) return list;
            string first = PickMission(names, role, roleLabel);
            if (first != null) list.Add(first);
            string label = string.IsNullOrEmpty(roleLabel) ? role : roleLabel;
            foreach (var n in names)
            {
                if (list.Contains(n)) continue;
                if (role == "zeus" && (string.IsNullOrEmpty(label) || n.IndexOf(label, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                list.Add(n);
            }
            return list;
        }

        /// <summary>
        /// A data package item as it goes into a mission: the event as it came (every detail kept), times set to now
        /// and stale a year on so it never drops off (marks don't stale out, v0.9.23), any old &lt;marti&gt; routing
        /// removed. Items read from KML have no CoT of their own and are written as TABTAK writes markers and shapes.
        /// </summary>
        public static string PackageItemCot(CotEvent e, DateTime nowUtc)
        {
            if (e.Source == null) return CotWriter.For(e);
            var x = new System.Xml.Linq.XElement(e.Source);
            string t = nowUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            x.SetAttributeValue("time", t);
            x.SetAttributeValue("start", t);
            x.SetAttributeValue("stale", (nowUtc + CotWriter.MarkLife).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            x.Element("detail")?.Elements("marti").Remove();
            return x.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        }

        /// <summary>The package's file name as the TAK Server takes it (letters, digits, space and . _ - ( ) only).</summary>
        public static string UploadName(string fileName)
        {
            var sb = new StringBuilder();
            foreach (char c in fileName ?? "") sb.Append(char.IsLetterOrDigit(c) || " ._-()".IndexOf(c) >= 0 ? c : '_');
            string n = sb.ToString().Trim();
            if (n.Length > 120) n = n.Substring(n.Length - 120);
            return n.Length == 0 ? "package.zip" : n;
        }

        public static string UploadMime(string file)
        {
            switch (Path.GetExtension(file ?? "").ToLowerInvariant())
            {
                case ".zip": case ".dpk": return "application/x-zip-compressed";
                case ".kmz": return "application/vnd.google-earth.kmz";
                case ".kml": return "application/vnd.google-earth.kml+xml";
                case ".cot": case ".xml": return "application/xml";
                default: return "application/octet-stream";
            }
        }

        /// <summary>Adds &lt;marti&gt;&lt;dest mission="..."/&gt;&lt;/marti&gt; so the TAK Server stores the event in that mission.</summary>
        public static string ToMission(string xml, string mission)
        {
            if (string.IsNullOrEmpty(mission) || xml == null) return xml;
            string tag = $"<marti><dest mission=\"{SecurityElement.Escape(mission)}\"/></marti>";
            int end = xml.LastIndexOf("</detail>", StringComparison.Ordinal);
            if (end >= 0) return xml.Insert(end, tag);
            int ev = xml.LastIndexOf("</event>", StringComparison.Ordinal);
            return ev < 0 ? xml : xml.Insert(ev, "<detail>" + tag + "</detail>");
        }

        /// <summary>Removes whole &lt;event&gt; elements from the front of the buffer and returns them.</summary>
        public static List<string> TakeEvents(StringBuilder buffer)
        {
            var list = new List<string>();
            string s = buffer.ToString();
            int pos = 0;
            while (true)
            {
                int start = s.IndexOf("<event", pos, StringComparison.Ordinal);
                if (start < 0) { pos = Math.Max(pos, s.Length - 6); break; }
                int gt = s.IndexOf('>', start);
                if (gt < 0) { pos = start; break; }
                int end;
                if (s[gt - 1] == '/') end = gt + 1;
                else
                {
                    int close = s.IndexOf("</event>", gt, StringComparison.Ordinal);
                    if (close < 0) { pos = start; break; }
                    end = close + "</event>".Length;
                }
                list.Add(s.Substring(start, end - start));
                pos = end;
            }
            buffer.Remove(0, Math.Min(pos, buffer.Length));
            if (buffer.Length > 1 << 20) buffer.Clear();
            return list;
        }

        public static string Ping(string user)
        {
            var now = DateTime.UtcNow;
            string T(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            return $"<event version=\"2.0\" uid=\"{SecurityElement.Escape(user)}-ping\" type=\"t-x-c-t\" how=\"h-g-i-g-o\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(20))}\"><point lat=\"0\" lon=\"0\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail/></event>";
        }

        public static string Tag(string xml, string tag)
        {
            var m = Regex.Match(xml ?? "", $"<(?:\\w+:)?{tag}>([^<]*)</(?:\\w+:)?{tag}>");
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        /// <summary>
        /// The request's subject: CN = the account, then the server's name entries, encoded in that order
        /// (CN first, as ATAK and ArmaTAK send it). .NET encodes a DN string last-to-first, so it is written reversed.
        /// </summary>
        public static string CsrSubject(string username, IEnumerable<KeyValuePair<string, string>> names)
        {
            string Dn(string v) => Regex.Replace(v ?? "", "[,=+<>#;\"\\\\]", "_");
            var parts = new List<string> { "CN=" + Dn(username) };
            parts.AddRange(names.Select(kv => kv.Key + "=" + Dn(kv.Value)));
            parts.Reverse();
            return string.Join(", ", parts);
        }

        /// <summary>A DER certificate request as PEM text, the form signClient reads.</summary>
        public static string CsrPem(byte[] der) =>
            "-----BEGIN CERTIFICATE REQUEST-----\n" + Convert.ToBase64String(der, Base64FormattingOptions.InsertLineBreaks).Replace("\r\n", "\n") +
            "\n-----END CERTIFICATE REQUEST-----\n";

        /// <summary>&lt;nameEntry name="O" value="TAK"/&gt; pairs from /Marti/api/tls/config.</summary>
        public static List<KeyValuePair<string, string>> NameEntries(string xml)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (Match m in Regex.Matches(xml ?? "", "<(?:\\w+:)?nameEntry\\b[^>]*>"))
            {
                var n = Regex.Match(m.Value, "name=\"([^\"]*)\"");
                var v = Regex.Match(m.Value, "value=\"([^\"]*)\"");
                if (n.Success && v.Success && Regex.IsMatch(n.Groups[1].Value, "^(O|OU|C|ST|L)$"))
                    list.Add(new KeyValuePair<string, string>(n.Groups[1].Value, v.Groups[1].Value));
            }
            return list;
        }

        /// <summary>A string field from a flat JSON object (enough for signClient's answer).</summary>
        public static string JsonString(string json, string key)
        {
            var m = Regex.Match(json ?? "", "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return null;
            return m.Groups[1].Value.Replace("\\n", "\n").Replace("\\r", "").Replace("\\/", "/").Replace("\\\"", "\"");
        }

        /// <summary>DER bytes from base64 or PEM text.</summary>
        public static byte[] Der(string text)
        {
            string b64 = Regex.Replace(text ?? "", "-----[A-Z ]+-----", "");
            b64 = Regex.Replace(b64, "\\s", "");
            return Convert.FromBase64String(b64);
        }

        /// <summary>Our own position as an ATAK-style position report, so TAK users and Zeus see us.</summary>
        public static string SelfReport(CotEvent self, string callsign, string version)
        {
            var now = DateTime.UtcNow;
            string T(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            string N(double v) => v.ToString("0.0000000", CultureInfo.InvariantCulture);
            string X(string v) => SecurityElement.Escape(v ?? "");
            string hae = double.IsNaN(self.Hae) ? "9999999.0" : self.Hae.ToString("0.0", CultureInfo.InvariantCulture);
            string type = string.IsNullOrEmpty(self.Type) || !self.Type.StartsWith("a-f") ? "a-f-G-U-C" : self.Type;
            var sb = new StringBuilder();
            sb.Append($"<event version=\"2.0\" uid=\"{X(self.Uid)}\" type=\"{X(type)}\" how=\"m-g\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(30))}\">");
            sb.Append($"<point lat=\"{N(self.Lat)}\" lon=\"{N(self.Lon)}\" hae=\"{hae}\" ce=\"9999999.0\" le=\"9999999.0\"/>");
            sb.Append("<detail>");
            sb.Append($"<takv device=\"{X(Environment.MachineName)}\" platform=\"TABTAK\" os=\"Windows\" version=\"{X(version)}\"/>");
            sb.Append($"<contact callsign=\"{X(callsign)}\"/>");
            sb.Append($"<uid Droid=\"{X(callsign)}\"/>");
            if (!string.IsNullOrEmpty(self.GroupName)) sb.Append($"<__group name=\"{X(self.GroupName)}\" role=\"{X(string.IsNullOrEmpty(self.GroupRole) ? "Team Member" : self.GroupRole)}\"/>");
            if (!double.IsNaN(self.Course)) sb.Append($"<track course=\"{self.Course.ToString("0.0", CultureInfo.InvariantCulture)}\" speed=\"{(double.IsNaN(self.Speed) ? 0 : self.Speed).ToString("0.0", CultureInfo.InvariantCulture)}\"/>");
            // v0.9.35: the pilot's TGP stream ArmaTAK put on our own position goes on with our PLI, so TAK users can
            // open it from our icon.
            if (self.Video != null && VideoFeed.IsSafe(self.Video)) sb.Append(self.Video.ToDetailXml(self.Uid, callsign));
            sb.Append("<__tabtak/></detail></event>");
            return sb.ToString();
        }
    }
}
