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
        readonly Card _ram = new Card("Barrettes de mémoire");
        readonly RButton _copy = new RButton("Copier les infos") { Enabled = false };
        string _key = "";

        public override string Title => "Système";

        public SystemModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Système", Theme.H1));
            _page.Add(Ui.Muted("L'essentiel du PC en un coup d'œil, et les outils de contrôle intégrés à Windows."));
            _page.Add(Ui.Row(_copy));
            _page.Add(_info);
            _page.Add(_ram);
            _page.Add(_license);
            _page.Add(_battery);

            var mem = new Card("Test de la mémoire (RAM)",
                "Lance l'outil de diagnostic mémoire de Windows. Le PC redémarre et teste la RAM pendant 10 à 20 minutes, le résultat s'affiche à la session suivante.");
            var memBtn = new RButton("Planifier le test");
            memBtn.Click += (s, e) => Runner.Tool(Runner.Sys("mdsched.exe"));
            mem.Controls.Add(Ui.Row(memBtn));
            if (!Env.IsWinPE) _page.Add(mem);
        }

        public override async void OnFirstShow()
        {
            var data = await Task.Run(() => Collect());
            FillInfo(data);
            FillRam(data);
            FillLicense(data);
            FillBattery(data);
        }

        class Data
        {
            public List<KeyValuePair<string, string>> Info = new List<KeyValuePair<string, string>>();
            public List<KeyValuePair<string, string>> Ram = new List<KeyValuePair<string, string>>();
            public string RamAdvice = "";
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

            try { CollectRam(d); } catch { }
            try { if (!Env.IsWinPE) d.Info.Add(KV("Windows 11", Windows11(d.Edition))); } catch { }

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

        /// <summary>Barrettes présentes, emplacements libres et vitesse réelle : ce qu'il faut savoir avant de commander de la RAM.</summary>
        static void CollectRam(Data d)
        {
            var sticks = Wmi.Query("SELECT * FROM Win32_PhysicalMemory");
            var arrays = Wmi.Query("SELECT MemoryDevices, MaxCapacity, MaxCapacityEx FROM Win32_PhysicalMemoryArray");
            var slots = (int)arrays.Sum(x => Wmi.Long(x, "MemoryDevices") ?? 0);
            var types = new Dictionary<long, string> { { 20, "DDR" }, { 21, "DDR2" }, { 24, "DDR3" }, { 26, "DDR4" }, { 30, "LPDDR4" }, { 34, "DDR5" }, { 35, "LPDDR5" } };
            string type = "";
            bool slow = false, soldered = false;
            foreach (var m in sticks)
            {
                if (types.TryGetValue(Wmi.Long(m, "SMBIOSMemoryType") ?? 0, out var t)) type = t;
                long rated = Wmi.Long(m, "Speed") ?? 0, real = Wmi.Long(m, "ConfiguredClockSpeed") ?? 0;
                if (real > 0 && rated > real + 100) slow = true;
                var form = Wmi.Long(m, "FormFactor") ?? 0;
                if (form == 0 || type.StartsWith("LP")) soldered = true;
                var part = (Wmi.Str(m, "Manufacturer") + " " + Wmi.Str(m, "PartNumber")).Trim();
                d.Ram.Add(KV(Wmi.Str(m, "DeviceLocator"), Fmt.Size(Wmi.Long(m, "Capacity") ?? 0, false) + (type.Length > 0 ? " " + type : "")
                    + (real > 0 ? " à " + real + " MT/s" : "") + (real > 0 && rated > real + 100 ? " (prévue pour " + rated + ")" : "") + (part.Length > 0 && !part.StartsWith("Unknown") ? " · " + part : "")));
            }
            if (sticks.Count == 0) return;
            var max = arrays.Sum(x => Wmi.Long(x, "MaxCapacityEx") ?? Wmi.Long(x, "MaxCapacity") ?? 0) * 1024;
            var free = slots - sticks.Count;
            var advice = new List<string>();
            if (type.StartsWith("LP")) advice.Add("Mémoire soudée (" + type + ") : elle ne peut pas être augmentée.");
            else if (free > 0) advice.Add(free + " emplacement(s) libre(s) sur " + slots + (max > 0 && max < 4L << 40 ? " (maximum annoncé : " + Fmt.Size(max, false) + ")" : "") + ". Prends la même norme" + (type.Length > 0 ? " (" + type + ")" : "") + " et si possible la même vitesse.");
            else if (slots > 0) advice.Add("Tous les emplacements sont pris" + (soldered ? " (une partie est peut-être soudée)" : " : pour augmenter, il faut remplacer des barrettes") + ".");
            if (sticks.Count == 1 && free > 0 && !type.StartsWith("LP")) advice.Add("Une seule barrette : en ajouter une identique active le double canal, sensible en jeu et sur une puce graphique intégrée.");
            if (slow) advice.Add("La mémoire tourne moins vite que prévu : profil XMP / EXPO à activer dans le BIOS (PC fixe), sauf si le PC est instable.");
            d.RamAdvice = string.Join(" ", advice);
        }

        /// <summary>Compatibilité avec Windows 11 : avis de Windows lui-même quand il l'a déjà calculé, sinon les deux critères qui bloquent le plus.</summary>
        static string Windows11(string edition)
        {
            if (edition.Contains("Windows 11")) return "déjà installé";
            if (edition.Contains("Server")) return "sans objet";
            var tpm2 = false;
            try { tpm2 = Wmi.Query("SELECT SpecVersion FROM Win32_Tpm", @"root\cimv2\Security\MicrosoftTpm").Any(t => Wmi.Str(t, "SpecVersion").StartsWith("2")); } catch { }
            var uefi = false;
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State")) uefi = k != null;
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\TargetVersionUpgradeExperienceIndicators"))
                foreach (var name in (k?.GetSubKeyNames() ?? new string[0]).OrderByDescending(n => n))
                    using (var v = k.OpenSubKey(name))
                    {
                        var upg = v?.GetValue("UpgEx") as string ?? "";
                        if (upg.Equals("Green", StringComparison.OrdinalIgnoreCase)) return "compatible d'après Windows";
                        if (upg.Equals("Red", StringComparison.OrdinalIgnoreCase) && tpm2 && uefi) return "refusé par Windows (processeur trop ancien, le plus souvent)";
                    }
            return tpm2 && uefi ? "TPM 2.0 et UEFI présents ; reste à vérifier le processeur (Intel 8e génération, Ryzen 2000 ou plus récent)"
                : "pas en l'état : " + (tpm2 ? "" : "TPM 2.0 absent ou désactivé dans le BIOS") + (!tpm2 && !uefi ? ", " : "") + (uefi ? "" : "démarrage en mode BIOS hérité au lieu d'UEFI");
        }

        static DateTime? ParseWmiDate(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 14) return null;
            return DateTime.TryParseExact(s.Substring(0, 14), "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var d) ? d : (DateTime?)null;
        }

        void FillInfo(Data d)
        {
            _info.Controls.Add(Ui.KeyValues(d.Info));
            _copy.Enabled = true;
            _copy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(string.Join(Environment.NewLine, d.Info.Concat(d.Ram).Select(kv => kv.Key + " : " + kv.Value)));
                    _copy.Text = "Copié !";
                }
                catch { _copy.Text = "Copie impossible"; }
            };
        }

        void FillRam(Data d)
        {
            if (d.Ram.Count == 0) { _ram.Controls.Add(Ui.Muted("Détail non disponible sur ce PC.")); return; }
            _ram.Controls.Add(Ui.KeyValues(d.Ram));
            if (d.RamAdvice.Length > 0) _ram.Controls.Add(Ui.Muted(d.RamAdvice));
        }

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
    }
}
