using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Cartes réseau, test de connexion pas à pas et test de débit.</summary>
    public class NetworkModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly Card _adapters = new Card("Cartes réseau");
        readonly LogBox _console = Ui.Console();
        readonly RButton _test = new RButton("Tester la connexion", true);
        readonly RButton _speed = new RButton("Tester le débit");

        public override string Title => "Réseau";

        public NetworkModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Réseau", Theme.H1));
            _page.Add(Ui.Muted("Configuration des cartes réseau et diagnostic de la connexion, étape par étape."));
            var refresh = new RButton("Actualiser");
            refresh.Click += (s, e) => { LoadAdapters(); var _ = LoadWifiAsync(); };
            _page.Add(Ui.Row(refresh));
            _page.Add(_adapters);

            var tests = new Card("Diagnostic", "Le test vérifie dans l'ordre : la box (passerelle), internet, la résolution des noms (DNS), puis l'accès aux sites sécurisés.");
            tests.Controls.Add(Ui.Row(_test, _speed));
            tests.Controls.Add(_console);
            _page.Add(tests);

            _test.Click += async (s, e) => await TestAsync();
            _speed.Click += async (s, e) => await SpeedAsync();
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            // Deux connexions par site au maximum par défaut : le test de débit en ouvre quatre
            ServicePointManager.DefaultConnectionLimit = Math.Max(16, ServicePointManager.DefaultConnectionLimit);
        }

        public override void OnFirstShow()
        {
            LoadAdapters();
            var _ = LoadWifiAsync();
        }

        /// <summary>Qualité du Wi-Fi (netsh) : signal, bande, débit négocié. Utile quand « internet rame ».</summary>
        async Task LoadWifiAsync()
        {
            if (Env.IsWinPE) return;
            var lines = new List<string>();
            await Runner.RunAsync(Runner.Sys("netsh.exe"), "wlan show interfaces", l => lines.Add(l));
            string Val(params string[] keys)
            {
                foreach (var l in lines)
                {
                    var i = l.IndexOf(':');
                    if (i <= 0) continue;
                    var k = l.Substring(0, i).Trim();
                    if (keys.Any(x => k.Equals(x, StringComparison.OrdinalIgnoreCase))) return l.Substring(i + 1).Trim();
                }
                return null;
            }
            var ssid = Val("SSID");
            var signal = Val("Signal");
            if (string.IsNullOrEmpty(ssid) || string.IsNullOrEmpty(signal)) return;
            int.TryParse(new string(signal.Where(char.IsDigit).ToArray()), out var pct);
            var band = Val("Bande", "Band");
            var radio = Val("Type de radio", "Radio type");
            var rx = Val("Vitesse de réception (Mbits/s)", "Receive rate (Mbps)");
            var quality = pct >= 70 ? "bon" : pct >= 45 ? "moyen" : "faible";
            _wifi?.Dispose();
            var card = _wifi = new Card("Wi-Fi");
            card.Controls.Add(Ui.KeyValues(new[]
            {
                new KeyValuePair<string, string>("Réseau", ssid),
                new KeyValuePair<string, string>("Signal", pct + " % (" + quality + ")"),
                new KeyValuePair<string, string>("Bande", band ?? "?"),
                new KeyValuePair<string, string>("Norme", radio ?? "?"),
                new KeyValuePair<string, string>("Débit négocié", rx != null ? rx + " Mb/s" : "?"),
            }));
            if (pct < 45) card.Controls.Add(Ui.Label("Signal faible : rapproche le PC de la box, préfère la bande 5 GHz ou un répéteur / un câble.", Theme.Body, Theme.Warning, true));
            _page.Body.Controls.Add(card);
            _page.Body.Controls.SetChildIndex(card, _page.Body.Controls.IndexOf(_adapters) + 1);
        }

        Card _wifi;

        static bool IsVirtual(NetworkInterface n)
            => new[] { "Hyper-V", "VirtualBox", "VMware", "vEthernet", "TAP-", "WireGuard", "Tailscale", "ZeroTier", "Loopback" }.Any(w => (n.Name + " " + n.Description).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

        void LoadAdapters()
        {
            foreach (var old in _adapters.Controls.Cast<Control>().Skip(1).ToList()) { _adapters.Controls.Remove(old); old.Dispose(); }
            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .OrderByDescending(n => n.OperationalStatus == OperationalStatus.Up)
                .ToList();
            foreach (var n in nics)
            {
                var up = n.OperationalStatus == OperationalStatus.Up;
                var props = n.GetIPProperties();
                var ipv4 = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address + "/" + PrefixOf(a)).ToList();
                var gw = props.GatewayAddresses.Select(g => g.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
                var dns = props.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();

                _adapters.Controls.Add(Ui.Label(n.Name + "  ·  " + (up ? "connectée" : "déconnectée"), Theme.Bold, up ? Theme.Success : Theme.Muted));
                if (!up) { _adapters.Controls.Add(Ui.Muted(n.Description)); continue; }
                _adapters.Controls.Add(Ui.KeyValues(new[]
                {
                    new KeyValuePair<string, string>("Carte", n.Description),
                    new KeyValuePair<string, string>("Vitesse", n.Speed >= 1_000_000_000 ? (n.Speed / 1e9).ToString("0.#") + " Gb/s" : n.Speed > 0 ? (n.Speed / 1_000_000) + " Mb/s" : "?"),
                    new KeyValuePair<string, string>("Adresse MAC", string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")))),
                    new KeyValuePair<string, string>("Adresse IP", string.Join(", ", ipv4)),
                    new KeyValuePair<string, string>("Passerelle (box)", gw.Count > 0 ? string.Join(", ", gw) : "aucune"),
                    new KeyValuePair<string, string>("DNS", dns.Count > 0 ? string.Join(", ", dns) : "aucun"),
                    new KeyValuePair<string, string>("DHCP", SafeDhcp(props)),
                }));
            }
        }

        static string PrefixOf(UnicastIPAddressInformation a)
        {
            try { return a.PrefixLength.ToString(); } catch { return "?"; }
        }

        static string SafeDhcp(IPInterfaceProperties p)
        {
            try { return p.GetIPv4Properties()?.IsDhcpEnabled == true ? "automatique" : "adresse fixe"; } catch { return "?"; }
        }

        void Write(string s) => _console.Line(s);

        async Task TestAsync()
        {
            _test.Enabled = false;
            _console.Clear();
            var problems = new List<string>();
            await Task.Run(() =>
            {
                var gw = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up)
                    .OrderBy(IsVirtual)   // la vraie carte d'abord, pas celle d'un VPN ou d'une machine virtuelle
                    .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                    .Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

                if (gw == null) { Write("✗ Aucune passerelle : le PC n'est relié à aucune box ou réseau (câble, Wi-Fi, pilote réseau ?)."); problems.Add("aucune box trouvée"); }
                else
                {
                    var box = Ping(gw.ToString(), "la box (" + gw + ")", 10);
                    if (box < 0) Write("  → Certaines box ne répondent pas à ce test. Si internet ne marche pas non plus : câble, Wi-Fi, box éteinte.");
                    else if (box > 0.05) { Write("  → Des paquets se perdent entre le PC et la box : signal Wi-Fi faible, câble ou prise défectueux."); problems.Add("pertes entre le PC et la box"); }
                }

                var net = Ping("1.1.1.1", "internet (1.1.1.1)", 10);
                if (net < 0) net = Ping("8.8.8.8", "internet (8.8.8.8)", 10);
                if (net > 0.05) { Write("  → Connexion instable : si la box répond bien, c'est la ligne ou l'opérateur."); problems.Add("connexion internet instable"); }

                var dns = false;
                try
                {
                    var sw = Stopwatch.StartNew();
                    Dns.GetHostAddresses("www.google.com");
                    dns = true;
                    Write("✓ Noms de sites (DNS) : OK en " + sw.ElapsedMilliseconds + " ms");
                }
                catch { Write("✗ Noms de sites (DNS) : échec" + (net >= 0 ? "  → internet marche mais pas le DNS : mets 1.1.1.1 dans la carte réseau, ou réinitialise le réseau (Réparations)." : ".")); problems.Add("DNS en panne"); }

                var web = false;
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("https://www.microsoft.com");
                    req.Method = "HEAD";
                    req.Timeout = 8000;
                    var sw = Stopwatch.StartNew();
                    string date;
                    try { using (var r = req.GetResponse()) date = r.Headers["Date"]; }
                    catch (WebException ex) when (ex.Response != null) { date = ex.Response.Headers["Date"]; }
                    web = true;
                    Write("✓ Sites sécurisés (HTTPS) : OK en " + sw.ElapsedMilliseconds + " ms");
                    // Une horloge fausse fait échouer les connexions sécurisées, les mails et Windows Update
                    if (DateTime.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var real))
                    {
                        var drift = Math.Abs((DateTime.UtcNow - real).TotalMinutes);
                        if (drift > 3) { Write("✗ Horloge du PC décalée de " + (drift > 120 ? (drift / 60).ToString("0") + " h" : drift.ToString("0") + " min") + "  → Réparations > Remettre à l'heure."); problems.Add("horloge décalée"); }
                        else Write("✓ Horloge du PC à l'heure");
                    }
                }
                catch (Exception ex) { Write("✗ Sites sécurisés (HTTPS) : " + ex.Message + "  → vérifie la date et l'heure du PC, le proxy ou l'antivirus."); problems.Add("sites sécurisés inaccessibles"); }
                if (net < 0 && !dns && !web) { Write("  → Le PC n'a pas du tout internet : redémarre la box, puis vois si un autre appareil marche."); problems.Add("pas d'internet"); }

                try
                {
                    using (var k = DesktopUser.OpenRegistry(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                        if (k?.GetValue("ProxyEnable") is int on && on == 1)
                        {
                            Write("! Un proxy est activé (" + (k.GetValue("ProxyServer") as string ?? "?") + ")  → normal en entreprise ; chez un particulier, c'est souvent la trace d'un logiciel indésirable (Paramètres > Réseau > Proxy).");
                            problems.Add("proxy activé");
                        }
                }
                catch { }
                try
                {
                    var hosts = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
                    var lines = System.IO.File.Exists(hosts) ? System.IO.File.ReadAllLines(hosts).Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0 && !l.EndsWith("localhost") && !l.Contains("docker.internal")).ToList() : new List<string>();
                    if (lines.Count > 0) Write("! Le fichier hosts redirige " + lines.Count + " adresse(s) : " + string.Join(", ", lines.Take(3)) + (lines.Count > 3 ? "…" : "") + "  → à vérifier si un site précis ne s'ouvre pas.");
                }
                catch { }
            });
            var summary = problems.Count == 0 ? "Connexion en ordre." : "À régler : " + string.Join(", ", problems.Distinct()) + ".";
            Write(summary);
            InterventionLog.Add("Diagnostic réseau", problems.Count == 0 ? Disks.HealthLevel.Good : Disks.HealthLevel.Caution, summary);
            _test.Enabled = true;
        }

        /// <summary>Part de paquets perdus (0 à 1), ou -1 si rien ne répond.</summary>
        double Ping(string host, string label, int count)
        {
            try
            {
                using (var p = new System.Net.NetworkInformation.Ping())
                {
                    var times = new List<long>();
                    for (int i = 0; i < count; i++)
                    {
                        var r = p.Send(host, 1500);
                        if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime);
                        else if (i == 2 && times.Count == 0) break;   // trois échecs d'affilée : inutile d'insister
                    }
                    if (times.Count == 0) { Write("✗ " + label + " : ne répond pas"); return -1; }
                    Write("✓ " + label + " : " + times.Average().ToString("0") + " ms en moyenne, " + times.Max() + " au pire, " + (count - times.Count) + " perte(s) sur " + count);
                    return (double)(count - times.Count) / count;
                }
            }
            catch (Exception ex) { Write("✗ " + label + " : " + (ex.InnerException ?? ex).Message); return -1; }
        }

        async Task SpeedAsync()
        {
            _speed.Enabled = false;
            Write("Test de débit (serveurs Cloudflare, environ 20 secondes)…");
            var down = await Task.Run(() => Measure(false));
            var up = await Task.Run(() => Measure(true));
            if (down > 0 || up > 0)
            {
                var text = "Descendant " + (down > 0 ? down.ToString("0") + " Mb/s" : "?") + ", montant " + (up > 0 ? up.ToString("0") + " Mb/s" : "?") + ".";
                Write("Résultat : " + text);
                InterventionLog.Add("Débit internet", down >= 8 ? Disks.HealthLevel.Good : Disks.HealthLevel.Caution, text);
            }
            _speed.Enabled = true;
        }

        /// <summary>
        /// 4 transferts en parallèle pendant ~8 secondes (une seule connexion ne remplit pas une fibre).
        /// La première seconde est ignorée (montée en vitesse). Retourne des Mb/s.
        /// </summary>
        double Measure(bool upload)
        {
            const int Streams = 4;
            const double Duration = 8;
            long total = 0, warm = 0;
            var sw = Stopwatch.StartNew();
            double warmAt = 0;
            string error = null;
            var tasks = Enumerable.Range(0, Streams).Select(i => Task.Run(() =>
            {
                var buffer = new byte[65536];
                try
                {
                    while (sw.Elapsed.TotalSeconds < Duration)
                    {
                        var req = (HttpWebRequest)WebRequest.Create(upload ? "https://speed.cloudflare.com/__up" : "https://speed.cloudflare.com/__down?bytes=100000000");
                        req.UserAgent = "RsolveBoiteAOutils/1.0";
                        req.Timeout = 15000;
                        req.ReadWriteTimeout = 15000;
                        if (upload)
                        {
                            req.Method = "POST";
                            req.ContentType = "application/octet-stream";
                            req.ContentLength = 25_000_000;
                            req.AllowWriteStreamBuffering = false;
                            using (var s = req.GetRequestStream())
                                for (long sent = 0; sent < req.ContentLength && sw.Elapsed.TotalSeconds < Duration; sent += buffer.Length)
                                {
                                    var n = (int)Math.Min(buffer.Length, req.ContentLength - sent);
                                    s.Write(buffer, 0, n);
                                    System.Threading.Interlocked.Add(ref total, n);
                                }
                            try { using (req.GetResponse()) { } } catch { }
                        }
                        else
                        {
                            using (var resp = req.GetResponse())
                            using (var s = resp.GetResponseStream())
                            {
                                int n;
                                while (sw.Elapsed.TotalSeconds < Duration && (n = s.Read(buffer, 0, buffer.Length)) > 0)
                                    System.Threading.Interlocked.Add(ref total, n);
                            }
                        }
                    }
                }
                catch (Exception ex) { error = ex.Message; }
            })).ToArray();

            // Mesure de départ après 1 seconde
            while (sw.Elapsed.TotalSeconds < 1 && !tasks.All(t => t.IsCompleted)) System.Threading.Thread.Sleep(50);
            warm = System.Threading.Interlocked.Read(ref total);
            warmAt = sw.Elapsed.TotalSeconds;
            Task.WaitAll(tasks, TimeSpan.FromSeconds(Duration + 20));
            var end = Math.Min(sw.Elapsed.TotalSeconds, Duration);
            var bytes = System.Threading.Interlocked.Read(ref total) - warm;
            if (bytes <= 0 || end <= warmAt)
            {
                Write((upload ? "Débit montant" : "Débit descendant") + " : test impossible" + (error != null ? " (" + error + ")" : "") + ".");
                return 0;
            }
            var mbps = bytes * 8 / (end - warmAt) / 1_000_000;
            Write((upload ? "Débit montant : " : "Débit descendant : ") + mbps.ToString("0.0") + " Mb/s");
            return mbps;
        }
    }
}
