using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Infos du PC, clé Windows, batterie, test mémoire et antivirus.</summary>
    public class SystemModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly Card _info = new Card("Ce PC");
        readonly Card _license = new Card("Licence Windows");
        readonly Card _battery = new Card("Batterie");
        readonly TextBox _avConsole = Ui.Console();
        string _key = "";

        public override string Title => "Système";

        public SystemModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Système", Theme.H1));
            _page.Add(Ui.Muted("L'essentiel du PC en un coup d'œil, et les outils de contrôle intégrés à Windows."));
            _page.Add(_info);
            _page.Add(_license);
            _page.Add(_battery);

            var mem = new Card("Test de la mémoire (RAM)",
                "Lance l'outil de diagnostic mémoire de Windows. Le PC redémarre et teste la RAM pendant 10 à 20 minutes, le résultat s'affiche à la session suivante.");
            var memBtn = new RButton("Planifier le test");
            memBtn.Click += (s, e) => Runner.Open(Runner.Sys("mdsched.exe"));
            mem.Controls.Add(Ui.Row(memBtn));
            if (!Env.IsWinPE) _page.Add(mem);

            var av = new Card("Analyse antivirus (Microsoft Defender)",
                "Analyse rapide : les endroits où les virus se cachent le plus (quelques minutes). Complète : tout le disque (long). Pense à mettre à jour les signatures avant.");
            var quick = new RButton("Analyse rapide", true);
            var full = new RButton("Analyse complète");
            var update = new RButton("Mettre à jour les signatures");
            quick.Click += async (s, e) => await Defender("-Scan -ScanType 1", quick);
            full.Click += async (s, e) => await Defender("-Scan -ScanType 2", full);
            update.Click += async (s, e) => await Defender("-SignatureUpdate", update);
            av.Controls.Add(Ui.Row(quick, full, update));
            av.Controls.Add(_avConsole);
            if (!Env.IsWinPE) _page.Add(av);
        }

        public override async void OnFirstShow()
        {
            var data = await Task.Run(() => Collect());
            FillInfo(data);
            FillLicense(data);
            FillBattery(data);
        }

        class Data
        {
            public List<KeyValuePair<string, string>> Info = new List<KeyValuePair<string, string>>();
            public string Edition = "", Activation = "", OemKey = "";
            public bool HasBattery;
            public long DesignMwh, FullMwh;
            public int Cycles = -1;
            public string BatteryError;
        }

        static KeyValuePair<string, string> KV(string k, string v) => new KeyValuePair<string, string>(k, v ?? "");

        static Data Collect()
        {
            var d = new Data();
            try
            {
                var os = Wmi.Query("SELECT Caption, Version, BuildNumber, LastBootUpTime, InstallDate FROM Win32_OperatingSystem").FirstOrDefault();
                var cs = Wmi.Query("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
                var cpu = Wmi.Query("SELECT Name FROM Win32_Processor").FirstOrDefault();
                var board = Wmi.Query("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
                var bios = Wmi.Query("SELECT SMBIOSBIOSVersion, ReleaseDate, SerialNumber FROM Win32_BIOS").FirstOrDefault();
                var gpus = Wmi.Query("SELECT Name FROM Win32_VideoController").Select(g => Wmi.Str(g, "Name"));

                d.Edition = os != null ? Wmi.Str(os, "Caption").Replace("Microsoft ", "") : "";
                d.Info.Add(KV("Nom du PC", Environment.MachineName));
                d.Info.Add(KV("Windows", d.Edition + (os != null ? " (build " + Wmi.Str(os, "BuildNumber") + ")" : "")));
                if (os != null)
                {
                    var boot = ParseWmiDate(Wmi.Str(os, "LastBootUpTime"));
                    var inst = ParseWmiDate(Wmi.Str(os, "InstallDate"));
                    if (inst.HasValue) d.Info.Add(KV("Installé le", inst.Value.ToString("dd/MM/yyyy")));
                    if (boot.HasValue)
                    {
                        var up = DateTime.Now - boot.Value;
                        d.Info.Add(KV("Allumé depuis", (int)up.TotalDays + " j " + up.Hours + " h" + (up.TotalDays > 7 ? " (un redémarrage ne ferait pas de mal)" : "")));
                    }
                }
                if (cs != null)
                {
                    d.Info.Add(KV("Fabricant / modèle", (Wmi.Str(cs, "Manufacturer") + " " + Wmi.Str(cs, "Model")).Trim()));
                    d.Info.Add(KV("Mémoire (RAM)", Fmt.Size(Wmi.Long(cs, "TotalPhysicalMemory") ?? 0, false)));
                }
                if (cpu != null) d.Info.Add(KV("Processeur", Wmi.Str(cpu, "Name")));
                d.Info.Add(KV("Carte graphique", string.Join(" + ", gpus)));
                if (board != null) d.Info.Add(KV("Carte mère", (Wmi.Str(board, "Manufacturer") + " " + Wmi.Str(board, "Product")).Trim()));
                if (bios != null)
                {
                    var bd = ParseWmiDate(Wmi.Str(bios, "ReleaseDate"));
                    d.Info.Add(KV("BIOS", Wmi.Str(bios, "SMBIOSBIOSVersion") + (bd.HasValue ? " du " + bd.Value.ToString("dd/MM/yyyy") : "")));
                    var sn = Wmi.Str(bios, "SerialNumber");
                    if (sn.Length > 3 && sn.IndexOf("filled", StringComparison.OrdinalIgnoreCase) < 0) d.Info.Add(KV("N° de série du PC", sn));
                }
            }
            catch (Exception ex) { d.Info.Add(KV("Erreur", ex.Message)); }

            // Clé gravée dans le BIOS (PC vendus avec Windows) et état d'activation
            try
            {
                var svc = Wmi.Query("SELECT OA3xOriginalProductKey FROM SoftwareLicensingService").FirstOrDefault();
                if (svc != null) d.OemKey = Wmi.Str(svc, "OA3xOriginalProductKey");
                var prod = Wmi.Query("SELECT LicenseStatus, Description FROM SoftwareLicensingProduct WHERE ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL").FirstOrDefault();
                if (prod != null)
                {
                    var st = Wmi.Long(prod, "LicenseStatus") ?? 0;
                    d.Activation = st == 1 ? "Activé" : st == 0 ? "Non activé" : "Période de grâce ou notification (code " + st + ")";
                    d.Activation += " · " + Wmi.Str(prod, "Description");
                }
            }
            catch { }

            // Batterie : rapport officiel de Windows (powercfg)
            try
            {
                d.HasBattery = Wmi.Query("SELECT Name FROM Win32_Battery").Any();
                if (d.HasBattery && !Env.IsWinPE)
                {
                    var tmpDir = RsolvePilotes.Infra.SecureTemp.NewDirectory("rsolve-batterie");
                    var xml = Path.Combine(tmpDir, "batterie.xml");
                    Runner.Capture(Runner.Sys("powercfg.exe"), "/batteryreport /xml /output \"" + xml + "\"", 30000);
                    try
                    {
                        if (File.Exists(xml))
                        {
                            var doc = new XmlDocument();
                            doc.Load(xml);
                            var ns = new XmlNamespaceManager(doc.NameTable);
                            ns.AddNamespace("b", doc.DocumentElement.NamespaceURI);
                            var bat = doc.SelectSingleNode("//b:Batteries/b:Battery", ns);
                            if (bat != null)
                            {
                                long.TryParse(bat.SelectSingleNode("b:DesignCapacity", ns)?.InnerText, out d.DesignMwh);
                                long.TryParse(bat.SelectSingleNode("b:FullChargeCapacity", ns)?.InnerText, out d.FullMwh);
                                if (int.TryParse(bat.SelectSingleNode("b:CycleCount", ns)?.InnerText, out var c)) d.Cycles = c;
                            }
                            File.Delete(xml);
                        }
                    }
                    finally
                    {
                        RsolvePilotes.Infra.SecureTemp.Delete(tmpDir);
                    }
                }
            }
            catch (Exception ex) { d.BatteryError = ex.Message; }
            return d;
        }

        static DateTime? ParseWmiDate(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 14) return null;
            return DateTime.TryParseExact(s.Substring(0, 14), "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var d) ? d : (DateTime?)null;
        }

        void FillInfo(Data d) => _info.Controls.Add(Ui.KeyValues(d.Info));

        void FillLicense(Data d)
        {
            _key = d.OemKey;
            _license.Controls.Add(Ui.KeyValues(new[]
            {
                KV("Édition", d.Edition),
                KV("Activation", string.IsNullOrEmpty(d.Activation) ? "?" : d.Activation),
                KV("Clé du BIOS", string.IsNullOrEmpty(_key) ? "Aucune (licence numérique, boîte ou volume)" : Mask(_key)),
            }));
            if (!string.IsNullOrEmpty(_key))
            {
                var show = new RButton("Afficher la clé");
                var copy = new RButton("Copier");
                var keyLabel = Ui.Label("", Theme.Mono, Theme.Accent);
                show.Click += (s, e) => keyLabel.Text = _key;
                copy.Click += (s, e) => { try { Clipboard.SetText(_key); } catch { } };
                _license.Controls.Add(Ui.Row(show, copy));
                _license.Controls.Add(keyLabel);
                _license.Controls.Add(Ui.Muted("Cette clé est liée à la carte mère : elle sert à réactiver Windows après une réinstallation sur ce même PC."));
            }
        }

        static string Mask(string key) => key.Length > 5 ? "•••••-•••••-•••••-•••••-" + key.Substring(key.Length - 5) : key;

        void FillBattery(Data d)
        {
            if (!d.HasBattery) { _battery.Controls.Add(Ui.Muted("Pas de batterie (PC fixe).")); return; }
            if (d.DesignMwh <= 0 || d.FullMwh <= 0)
            {
                _battery.Controls.Add(Ui.Muted("Capacités non disponibles" + (d.BatteryError != null ? " : " + d.BatteryError : ".")));
                return;
            }
            var ratio = Math.Min(1.0, (double)d.FullMwh / d.DesignMwh);
            var pct = (int)Math.Round(ratio * 100);
            var color = pct >= 80 ? Theme.Success : pct >= 60 ? Theme.Warning : Theme.Danger;
            _battery.Controls.Add(Ui.Label(pct + " % de la capacité d'origine", Theme.H2, color));
            var bar = new FillBar { Height = 10 };
            bar.Set(ratio, color);
            _battery.Controls.Add(bar);
            _battery.Controls.Add(Ui.Muted(Fmt.Num(d.FullMwh) + " mWh aujourd'hui sur " + Fmt.Num(d.DesignMwh) + " mWh neuve"
                                           + (d.Cycles >= 0 ? " · " + Fmt.Num(d.Cycles) + " cycles de charge" : "")
                                           + (pct < 60 ? ". Batterie à remplacer." : pct < 80 ? ". Batterie fatiguée, autonomie réduite." : ". Batterie en bon état.")));
            var report = new RButton("Ouvrir le rapport complet");
            report.Click += (s, e) =>
            {
                var html = Path.Combine(Env.DataDir("Rapports"), "Batterie_" + Env.SafeFileName(Environment.MachineName) + ".html");
                Runner.Capture(Runner.Sys("powercfg.exe"), "/batteryreport /output \"" + html + "\"", 30000);
                if (File.Exists(html)) Runner.Open(html);
            };
            _battery.Controls.Add(Ui.Row(report));
        }

        async Task Defender(string args, RButton button)
        {
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
            if (!File.Exists(exe)) { _avConsole.AppendText("Microsoft Defender introuvable (autre antivirus installé ?)." + Environment.NewLine); return; }
            button.Enabled = false;
            _avConsole.AppendText("> MpCmdRun " + args + Environment.NewLine);
            var code = await Runner.RunAsync(exe, args, l => Safe(() => _avConsole.AppendText(l + Environment.NewLine)));
            Safe(() =>
            {
                _avConsole.AppendText(code == 0 ? "Terminé, rien de détecté." + Environment.NewLine
                    : code == 2 ? "Menaces détectées : ouvre Sécurité Windows pour les traiter." + Environment.NewLine
                    : "Terminé (code " + code + ")." + Environment.NewLine);
                button.Enabled = true;
            });
        }
    }
}
