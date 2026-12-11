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
        readonly TextBox _console = Ui.Console();
        readonly RButton _test = new RButton("Tester la connexion", true);
        readonly RButton _speed = new RButton("Tester le débit");

        public override string Title => "Réseau";

        public NetworkModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Réseau", Theme.H1));
            _page.Add(Ui.Muted("Configuration des cartes réseau et diagnostic de la connexion, étape par étape."));
            _page.Add(_adapters);

            var tests = new Card("Diagnostic", "Le test vérifie dans l'ordre : la box (passerelle), internet, la résolution des noms (DNS), puis l'accès aux sites sécurisés.");
            tests.Controls.Add(Ui.Row(_test, _speed));
            tests.Controls.Add(_console);
            _page.Add(tests);

            _test.Click += async (s, e) => await TestAsync();
            _speed.Click += async (s, e) => await SpeedAsync();
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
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
            var card = new Card("Wi-Fi");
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

        void LoadAdapters()
        {
            while (_adapters.Controls.Count > 1) _adapters.Controls.RemoveAt(1);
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
                    new KeyValuePair<string, string>("Vitesse", n.Speed > 0 ? (n.Speed / 1_000_000) + " Mb/s" : "?"),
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

        void Write(string s) => Safe(() => _console.AppendText(s + Environment.NewLine));

        async Task TestAsync()
        {
            _test.Enabled = false;
            _console.Clear();
            await Task.Run(() =>
            {
                var gw = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up)
                    .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                    .Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

                if (gw == null) Write("✗ Aucune passerelle : le PC n'est relié à aucune box ou réseau (câble, Wi-Fi, pilote réseau ?).");
                else if (!Ping(gw.ToString(), "la box (" + gw + ")")) Write("  → Vérifie le câble ou le Wi-Fi, et que la box est allumée.");

                var net = Ping("1.1.1.1", "internet (1.1.1.1)") | Ping("8.8.8.8", "internet (8.8.8.8)");
                if (!net) Write("  → La box ne donne pas accès à internet (panne opérateur, box à redémarrer).");

                try
                {
                    var sw = Stopwatch.StartNew();
                    Dns.GetHostAddresses("www.google.com");
                    Write("✓ Résolution des noms (DNS) : OK en " + sw.ElapsedMilliseconds + " ms");
                }
                catch { Write("✗ Résolution des noms (DNS) : échec  → change de DNS (1.1.1.1) ou réinitialise le réseau."); }

                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("https://www.microsoft.com");
                    req.Method = "HEAD";
                    req.Timeout = 8000;
                    var sw = Stopwatch.StartNew();
                    using (req.GetResponse()) { }
                    Write("✓ Sites sécurisés (HTTPS) : OK en " + sw.ElapsedMilliseconds + " ms");
                }
                catch (WebException ex) when (ex.Response != null) { Write("✓ Sites sécurisés (HTTPS) : OK"); }
                catch (Exception ex) { Write("✗ Sites sécurisés (HTTPS) : " + ex.Message + "  → vérifie la date et l'heure du PC, le proxy ou l'antivirus."); }
            });
            Write("Test terminé.");
            _test.Enabled = true;
        }

        bool Ping(string host, string label)
        {
            try
            {
                using (var p = new System.Net.NetworkInformation.Ping())
                {
                    var times = new List<long>();
                    for (int i = 0; i < 4; i++)
                    {
                        var r = p.Send(host, 1500);
                        if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime);
                    }
                    if (times.Count == 0) { Write("✗ " + label + " : ne répond pas"); return false; }
                    Write("✓ " + label + " : " + times.Average().ToString("0") + " ms, " + (4 - times.Count) + " perte(s) sur 4");
                    return true;
                }
            }
            catch (Exception ex) { Write("✗ " + label + " : " + ex.Message); return false; }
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
