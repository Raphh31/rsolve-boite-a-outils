using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Bilan express : tour complet du PC en un clic (vert / orange / rouge) et rapport d'intervention pour le client.
    /// </summary>
    public class SummaryModule : ModuleView
    {
        public class Check
        {
            public string Area = "";
            public string Text = "";
            public string Advice = "";
            public HealthLevel Level = HealthLevel.Good;
        }

        readonly ScrollPage _page = new ScrollPage();
        readonly VStack _results = new VStack { BackColor = Theme.Bg };
        readonly Label _headline = Ui.Label("", Theme.H2);
        readonly RButton _run = new RButton("Lancer le bilan", true);
        readonly RButton _export = new RButton("Créer le rapport d'intervention");
        readonly TextBox _client = Ui.Input();
        readonly TextBox _notes = new TextBox { Multiline = true, Height = 110, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Body, ScrollBars = ScrollBars.Vertical };
        List<Check> _checks = new List<Check>();
        readonly VStack _session = new VStack { BackColor = Theme.Surface };
        string _pcLine = "";

        public override string Title => "Bilan";

        public SummaryModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Bilan express", Theme.H1));
            _page.Add(Ui.Muted("Le tour complet du PC en une minute : disques, espace libre, Windows, sécurité, mises à jour, plantages. Le point de départ de chaque dépannage."));
            _page.Add(Ui.Row(_run));
            _page.Add(_headline);
            _page.Add(_results);

            var session = new Card("Tests et opérations de la séance",
                "Rempli tout seul au fil de l'intervention (tests de surface, de vitesse, de chauffe, benchmark, pilotes, nettoyage, réparations, sauvegarde) et repris dans le rapport.");
            session.Controls.Add(_session);
            _page.Add(session);
            InterventionLog.Changed += () => Safe(RefreshSession);
            RefreshSession();

            var report = new Card("Rapport d'intervention",
                "Un compte rendu propre à donner au client : état du PC, ce qui a été fait, tes conseils. Avec le logo Rsolve.");
            _client.Width = 320;
            report.Controls.Add(Ui.Row(Ui.Label("Client :", Theme.Body, Theme.Muted), _client));
            report.Controls.Add(Ui.Label("Ce qui a été fait et conseils (une ligne par point) :", Theme.Body, Theme.Muted));
            report.Controls.Add(_notes);
            report.Controls.Add(Ui.Row(_export));
            _page.Add(report);

            _run.Click += async (s, e) => await RunAsync();
            _export.Click += (s, e) => Export();
        }

        public override async void OnFirstShow() => await RunAsync();

        async Task RunAsync()
        {
            _run.Enabled = false;
            _headline.Text = "Bilan en cours…";
            _headline.ForeColor = Theme.Muted;
            _results.Controls.Clear();
            _checks = await Task.Run(() => Collect(out _pcLine));
            ShowResults();
            _run.Enabled = true;
        }

        void RefreshSession()
        {
            _session.SuspendLayout();
            _session.Controls.Clear();
            var items = InterventionLog.All();
            if (items.Count == 0) _session.Controls.Add(Ui.Muted("Rien pour l'instant."));
            foreach (var e in items)
            {
                var color = Ui.LevelColor(e.Level);
                var row = Ui.Row(new Pill(e.Time.ToString("HH:mm"), color, Pill.SoftOf(color)), Ui.Label(e.Area, Theme.Bold));
                _session.Controls.Add(row);
                _session.Controls.Add(Ui.Label(e.Text, Theme.Body, Theme.Text, true));
            }
            _session.ResumeLayout();
        }

        void ShowResults()
        {
            _results.Controls.Clear();
            var bad = _checks.Count(c => c.Level == HealthLevel.Bad);
            var caution = _checks.Count(c => c.Level == HealthLevel.Caution);
            _headline.Text = bad > 0 ? bad + " point(s) à traiter en priorité" + (caution > 0 ? ", " + caution + " à surveiller" : "")
                : caution > 0 ? caution + " point(s) à surveiller, rien d'urgent" : "Tout est en ordre";
            _headline.ForeColor = bad > 0 ? Theme.Danger : caution > 0 ? Theme.Warning : Theme.Success;
            _results.Controls.Add(Ui.Muted(_pcLine));
            foreach (var c in _checks.OrderByDescending(x => (int)x.Level == 2 ? 3 : (int)x.Level == 1 ? 2 : (int)x.Level == 3 ? 1 : 0))
            {
                var color = Ui.LevelColor(c.Level);
                var card = new Card { Padding = new Padding(14, 8, 14, 8), Margin = new Padding(0, 0, 0, 6) };
                var label = c.Level == HealthLevel.Good ? "OK" : c.Level == HealthLevel.Caution ? "À surveiller" : c.Level == HealthLevel.Bad ? "À traiter" : "Info";
                card.Controls.Add(Ui.Row(new Pill(label, color, Pill.SoftOf(color)), Ui.Label(c.Area, Theme.Bold)));
                card.Controls.Add(Ui.Label(c.Text, Theme.Body, Theme.Text, true));
                if (!string.IsNullOrEmpty(c.Advice)) card.Controls.Add(Ui.Muted("→ " + c.Advice));
                _results.Controls.Add(card);
            }
        }

        // ---------- Collecte ----------

        static Check C(string area, HealthLevel level, string text, string advice = "")
            => new Check { Area = area, Level = level, Text = text, Advice = advice };

        static List<Check> Collect(out string pcLine)
        {
            var list = new List<Check>();
            pcLine = Environment.MachineName;
            // Les capteurs démarrent tout de suite : ils ont le temps de s'initialiser pendant le reste du bilan
            if (!Env.IsWinPE) { try { Perf.HardwareMonitor.Start(); } catch { } }

            // Identité
            try
            {
                var os = Wmi.Query("SELECT Caption, BuildNumber, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
                var cs = Wmi.Query("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
                var cpu = Wmi.Query("SELECT Name FROM Win32_Processor").FirstOrDefault();
                var ram = cs != null ? Wmi.Long(cs, "TotalPhysicalMemory") ?? 0 : 0;
                pcLine = Environment.MachineName + "  ·  " + (cs != null ? (Wmi.Str(cs, "Manufacturer") + " " + Wmi.Str(cs, "Model")).Trim() : "")
                         + "  ·  " + (cpu != null ? Wmi.Str(cpu, "Name") : "") + "  ·  " + Fmt.Size(ram, false) + " de RAM"
                         + (os != null && !Env.IsWinPE ? "  ·  " + Wmi.Str(os, "Caption").Replace("Microsoft ", "") + " (build " + Wmi.Str(os, "BuildNumber") + ")" : "");

                if (!Env.IsWinPE)
                {
                    var gb = ram / 1073741824.0;
                    list.Add(gb < 7.5
                        ? C("Mémoire", HealthLevel.Caution, Fmt.Size(ram, false) + " de RAM : un peu juste pour Windows 11 et un navigateur moderne.", "Passer à 16 Go si la carte mère le permet.")
                        : C("Mémoire", HealthLevel.Good, Fmt.Size(ram, false) + " de RAM."));

                    if (os != null)
                    {
                        var boot = Wmi.Str(os, "LastBootUpTime");
                        if (boot.Length >= 14 && DateTime.TryParseExact(boot.Substring(0, 14), "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var b))
                        {
                            var days = (DateTime.Now - b).TotalDays;
                            if (days > 7) list.Add(C("Redémarrage", HealthLevel.Caution, "Allumé sans redémarrer depuis " + (int)days + " jours (la mise en veille rapide ne compte pas).", "Redémarrer de temps en temps règle beaucoup de lenteurs."));
                        }
                    }
                }
            }
            catch { }

            // Disques
            try
            {
                foreach (var d in DiskScanner.Scan(null).Where(x => !x.IsRemovable))
                {
                    var txt = d.Title + " (" + d.Kind + ", " + Fmt.Size(d.Size) + ") : " + (d.Level == HealthLevel.Unknown ? "santé inconnue" : "santé " + d.Health + " %")
                              + (d.TemperatureC.HasValue ? ", " + d.TemperatureC + " °C" : "");
                    var advice = d.FirmwareWarning.Length > 0 ? d.FirmwareWarning + " " + d.Advice.FirstOrDefault()
                        : d.Problems.FirstOrDefault() ?? (d.Level == HealthLevel.Bad ? "Sauvegarder les données et remplacer le disque." : "");
                    list.Add(C("Disque", d.Level, txt, advice));
                }
            }
            catch (Exception ex) { list.Add(C("Disque", HealthLevel.Unknown, "Lecture impossible : " + ex.Message)); }

            // Espace libre
            foreach (var drive in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed && !(Env.IsWinPE && x.Name.StartsWith("X"))))
            {
                try
                {
                    var free = (double)drive.AvailableFreeSpace / drive.TotalSize;
                    if (drive.TotalSize < 2L * 1024 * 1024 * 1024) continue;
                    var level = free < 0.08 ? HealthLevel.Bad : free < 0.15 ? HealthLevel.Caution : HealthLevel.Good;
                    list.Add(C("Espace " + drive.Name.TrimEnd('\\'), level, Fmt.Size(drive.AvailableFreeSpace) + " libres sur " + Fmt.Size(drive.TotalSize) + " (" + (int)(free * 100) + " %).",
                        level == HealthLevel.Good ? "" : "Module Nettoyage, puis déplacer photos et vidéos sur un disque externe."));
                }
                catch { }
            }

            if (!Env.IsWinPE)
            {
                // Activation
                try
                {
                    var prod = Wmi.Query("SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL").FirstOrDefault();
                    var st = prod != null ? Wmi.Long(prod, "LicenseStatus") ?? 0 : 0;
                    list.Add(st == 1 ? C("Activation", HealthLevel.Good, "Windows est activé.")
                        : C("Activation", HealthLevel.Caution, "Windows n'est pas activé.", "Module Système : la clé du BIOS permet souvent de le réactiver."));
                }
                catch { }

                // Antivirus (Centre de sécurité Windows)
                try
                {
                    var avs = Wmi.Query("SELECT displayName, productState FROM AntiVirusProduct", @"root\SecurityCenter2");
                    foreach (var av in avs)
                    {
                        var state = Wmi.Long(av, "productState") ?? 0;
                        bool on = ((state >> 12) & 0xF) == 1;
                        bool upToDate = ((state >> 4) & 0xF) == 0;
                        var name = Wmi.Str(av, "displayName");
                        if (!on) continue;   // les antivirus désactivés (Defender quand un autre est actif) ne comptent pas
                        list.Add(upToDate ? C("Antivirus", HealthLevel.Good, name + " actif et à jour.")
                            : C("Antivirus", HealthLevel.Caution, name + " actif mais pas à jour.", "Mettre à jour les signatures (module Système)."));
                    }
                    if (!avs.Any(a => (((Wmi.Long(a, "productState") ?? 0) >> 12) & 0xF) == 1))
                        list.Add(C("Antivirus", HealthLevel.Bad, avs.Count == 0 ? "Aucun antivirus détecté." : "Aucun antivirus actif.", "Réactiver Microsoft Defender dans Sécurité Windows."));
                }
                catch { }

                // Mises à jour Windows
                try
                {
                    DateTime last = DateTime.MinValue;
                    foreach (var q in Wmi.Query("SELECT InstalledOn FROM Win32_QuickFixEngineering"))
                        if (DateTime.TryParse(Wmi.Str(q, "InstalledOn"), System.Globalization.CultureInfo.GetCultureInfo("en-US"), System.Globalization.DateTimeStyles.None, out var d) && d > last && d <= DateTime.Now)
                            last = d;
                    if (last > DateTime.MinValue)
                    {
                        var days = (DateTime.Now - last).TotalDays;
                        list.Add(days > 60
                            ? C("Mises à jour Windows", HealthLevel.Caution, "Dernière mise à jour installée il y a " + (int)days + " jours.", "Lancer Windows Update (ou Réparations > Réinitialiser Windows Update si bloqué).")
                            : C("Mises à jour Windows", HealthLevel.Good, "Dernière mise à jour il y a " + (int)days + " jours."));
                    }
                }
                catch { }

                // Redémarrage en attente
                if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")
                    || KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                    list.Add(C("Redémarrage", HealthLevel.Caution, "Un redémarrage est en attente pour finir des mises à jour."));

                // Compatibilité Windows 11 (TPM et démarrage sécurisé)
                try
                {
                    bool tpm = false, secure = false;
                    try { tpm = Wmi.Query("SELECT IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm", @"root\cimv2\Security\MicrosoftTpm").Any(t => Wmi.Str(t, "IsEnabled_InitialValue") == "True"); } catch { }
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                        secure = k?.GetValue("UEFISecureBootEnabled") is int v && v == 1;
                    list.Add(C("TPM et démarrage sécurisé", tpm && secure ? HealthLevel.Good : HealthLevel.Unknown,
                        "TPM " + (tpm ? "actif" : "absent ou désactivé") + ", démarrage sécurisé " + (secure ? "actif" : "désactivé") + ".",
                        tpm && secure ? "" : "Nécessaires pour Windows 11 : à activer dans le BIOS (fTPM / PTT, Secure Boot)."));
                }
                catch { }

                // Programmes au démarrage
                try
                {
                    int n = 0;
                    foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
                        using (var root = RegistryKey.OpenBaseKey(hive, view))
                        using (var run = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                            n += run?.GetValueNames().Length ?? 0;
                    if (n > 12) list.Add(C("Démarrage", HealthLevel.Caution, n + " programmes se lancent au démarrage.", "Module Démarrage : désactiver ce qui ne sert pas, le PC démarrera plus vite."));
                }
                catch { }
            }

            // Plantages sur 30 jours
            try
            {
                int bsod = 0, power = 0, disk = 0;
                var q = new EventLogQuery("System", PathType.LogName,
                    "*[System[(EventID=41 or EventID=1001 or EventID=7 or EventID=153) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]");
                if (!Env.IsWinPE)
                    using (var reader = new EventLogReader(q))
                        for (var r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                            using (r)
                            {
                                var src = r.ProviderName ?? "";
                                if (r.Id == 41 && src.Contains("Kernel-Power")) power++;
                                else if (r.Id == 1001 && (src.Contains("WER-SystemErrorReporting") || src == "BugCheck")) bsod++;
                                else if (src == "disk") disk++;
                            }
                if (!Env.IsWinPE)
                {
                    var level = bsod > 2 || disk > 0 ? HealthLevel.Bad : bsod > 0 || power > 2 ? HealthLevel.Caution : HealthLevel.Good;
                    list.Add(C("Plantages (30 jours)", level, bsod + " écran(s) bleu(s), " + power + " arrêt(s) brutal(aux), " + disk + " erreur(s) disque.",
                        level == HealthLevel.Good ? "" : "Module Plantages pour le détail et les pistes."));
                }
            }
            catch { }

            if (!Env.IsWinPE)
            {
                try { var w = WindowsSupport(); if (w != null) list.Add(w); } catch { }

                // Périphériques sans pilote ou en erreur
                try
                {
                    var missing = RsolvePilotes.Services.MissingDeviceService.GetMissing();
                    if (missing.Count > 0)
                        list.Add(C("Pilotes", HealthLevel.Caution, missing.Count + " périphérique(s) sans pilote ou en erreur : " + string.Join(", ", missing.Take(3).Select(m => m.Name)) + (missing.Count > 3 ? "…" : "") + ".",
                            "Module Pilotes : analyse et installation depuis Windows Update et le Catalogue Microsoft."));
                    else list.Add(C("Pilotes", HealthLevel.Good, "Tous les périphériques ont un pilote qui fonctionne."));
                }
                catch { }

                // Températures au repos (le bilan tourne PC au calme)
                try
                {
                    for (int i = 0; i < 24 && Perf.HardwareMonitor.Last == null && !Perf.HardwareMonitor.Failed; i++) System.Threading.Thread.Sleep(250);
                    var k = Perf.HardwareMonitor.Last?.Key;
                    if (k != null && (k.CpuTemp.HasValue || k.GpuTemp.HasValue))
                    {
                        var hot = k.CpuTemp >= 80 || k.GpuTemp >= 80;
                        var warm = k.CpuTemp >= 65 || k.GpuTemp >= 65;
                        var t = (k.CpuTemp.HasValue ? "processeur " + k.CpuTemp.Value.ToString("0") + " °C" : "") + (k.CpuTemp.HasValue && k.GpuTemp.HasValue ? ", " : "")
                                + (k.GpuTemp.HasValue ? "carte graphique " + k.GpuTemp.Value.ToString("0") + " °C" : "");
                        list.Add(C("Températures au repos", hot ? HealthLevel.Bad : warm ? HealthLevel.Caution : HealthLevel.Good, t + ".",
                            hot || warm ? "Chaud pour un PC au calme : dépoussiérer, vérifier les ventilateurs, puis le Test de chauffe du module Performances." : ""));
                    }
                }
                catch { }
            }

            // BitLocker : à savoir AVANT de toucher au BIOS, au TPM, à la carte mère ou aux disques
            try { list.AddRange(BitLockerChecks()); } catch { }

            // Points de restauration
            if (!Env.IsWinPE)
            {
                try
                {
                    var last = RsolvePilotes.Services.BackupService.LastRestorePoint();
                    list.Add(last.HasValue
                        ? C("Points de restauration", HealthLevel.Good, "Dernier point de restauration le " + last.Value.ToString("dd/MM/yyyy à HH:mm") + ".")
                        : C("Points de restauration", HealthLevel.Caution, "Aucun point de restauration (ou protection du système désactivée).",
                            "Réparations > Créer un point de restauration, avant d'installer des pilotes ou de désinstaller des logiciels."));
                }
                catch { }
            }

            // Batterie
            try
            {
                var bat = Wmi.Query("SELECT DesignedCapacity FROM BatteryStaticData", @"root\wmi").FirstOrDefault();
                var full = Wmi.Query("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", @"root\wmi").FirstOrDefault();
                if (bat != null && full != null)
                {
                    var design = Wmi.Long(bat, "DesignedCapacity") ?? 0;
                    var now = Wmi.Long(full, "FullChargedCapacity") ?? 0;
                    if (design > 0 && now > 0)
                    {
                        var pct = (int)Math.Min(100, 100.0 * now / design);
                        list.Add(C("Batterie", pct < 60 ? HealthLevel.Bad : pct < 80 ? HealthLevel.Caution : HealthLevel.Good,
                            pct + " % de sa capacité d'origine.", pct < 60 ? "Batterie à remplacer." : ""));
                    }
                }
            }
            catch { }

            return list;
        }

        /// <summary>
        /// Version de Windows encore mise à jour par Microsoft ? Dates des éditions grand public (Famille, Pro).
        /// Sources : cycle de vie Microsoft (Windows 11 24H2 Famille/Pro arrêté le 13 octobre 2026, 25H2 jusqu'au
        /// 12 octobre 2027, 26H2 jusqu'au 10 octobre 2028 ; Windows 10 arrêté le 14 octobre 2025, ESU gratuites
        /// pour les particuliers jusqu'en octobre 2027).
        /// </summary>
        static Check WindowsSupport()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (k == null) return null;
                int.TryParse(k.GetValue("CurrentBuild") as string ?? "", out var build);
                var display = k.GetValue("DisplayVersion") as string ?? "";
                var edition = k.GetValue("EditionID") as string ?? "";
                var now = DateTime.Now;
                if (build > 0 && build < 22000)
                    return C("Version de Windows", HealthLevel.Caution, "Windows 10 n'est plus mis à jour par Microsoft depuis le 14 octobre 2025 (sauf inscription aux mises à jour de sécurité étendues, ESU).",
                        "Passer à Windows 11 si le PC est compatible (TPM 2.0, processeur récent), sinon activer l'ESU dans Windows Update.");
                if (edition.IndexOf("Enterprise", StringComparison.OrdinalIgnoreCase) >= 0 || edition.IndexOf("Education", StringComparison.OrdinalIgnoreCase) >= 0)
                    return C("Version de Windows", HealthLevel.Unknown, "Windows 11 " + display + " (" + edition + ") : les dates de fin de support des éditions Entreprise sont plus longues, à vérifier côté entreprise.");
                var ends = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
                {
                    { "21H2", new DateTime(2023, 10, 10) }, { "22H2", new DateTime(2024, 10, 8) }, { "23H2", new DateTime(2025, 11, 11) },
                    { "24H2", new DateTime(2026, 10, 13) }, { "25H2", new DateTime(2027, 10, 12) }, { "26H2", new DateTime(2028, 10, 10) },
                };
                if (!ends.TryGetValue(display, out var end))
                    return C("Version de Windows", HealthLevel.Good, "Windows 11 " + display + " (build " + build + ").");
                var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
                if (now > end)
                    return C("Version de Windows", HealthLevel.Bad, "Windows 11 " + display + " ne reçoit plus de mises à jour de sécurité depuis le " + end.ToString("d MMMM yyyy", fr) + ".",
                        "Installer la dernière version de Windows 11 depuis Windows Update (gratuit, sans perte de données).");
                if ((end - now).TotalDays < 90)
                    return C("Version de Windows", HealthLevel.Caution, "Windows 11 " + display + " : fin des mises à jour le " + end.ToString("d MMMM yyyy", fr) + ".",
                        "Prévoir le passage à la version suivante depuis Windows Update.");
                return C("Version de Windows", HealthLevel.Good, "Windows 11 " + display + ", mis à jour jusqu'au " + end.ToString("d MMMM yyyy", fr) + ".");
            }
        }

        /// <summary>État BitLocker des lecteurs (chiffrement, protection, verrouillage dans WinPE).</summary>
        static IEnumerable<Check> BitLockerChecks()
        {
            var result = new List<Check>();
            foreach (ManagementObject v in Wmi.Query("SELECT DriveLetter, ProtectionStatus, ConversionStatus FROM Win32_EncryptableVolume", @"root\CIMV2\Security\MicrosoftVolumeEncryption"))
            {
                var letter = Wmi.Str(v, "DriveLetter");
                if (letter.Length == 0 || (Env.IsWinPE && letter.StartsWith("X", StringComparison.OrdinalIgnoreCase))) continue;
                var protection = Wmi.Long(v, "ProtectionStatus") ?? 0;
                var conversion = Wmi.Long(v, "ConversionStatus") ?? 0;
                if (conversion == 0 && protection == 0) continue;   // pas chiffré

                bool locked = false;
                try { locked = Convert.ToInt64(v.InvokeMethod("GetLockStatus", null, null)?["LockStatus"] ?? 0) == 1; } catch { }

                if (locked)
                    result.Add(C("BitLocker " + letter, HealthLevel.Bad, letter + " est chiffré et verrouillé : ses fichiers sont illisibles tant qu'il n'est pas déverrouillé.",
                        Env.IsWinPE ? "Outils WinPE > BitLocker > Déverrouiller, avec la clé de récupération (compte Microsoft du client : aka.ms/myrecoverykey)."
                                    : "Déverrouiller le lecteur avec son mot de passe ou sa clé de récupération."));
                else if (protection == 1)
                    result.Add(C("BitLocker " + letter, HealthLevel.Unknown, letter + " est chiffré avec BitLocker" + (conversion == 2 ? " (chiffrement en cours)" : "") + ".",
                        "Noter la clé de récupération AVANT toute mise à jour du BIOS, changement de carte mère, effacement du TPM ou déplacement du disque (compte Microsoft du client : aka.ms/myrecoverykey, ou « manage-bde -protectors -get " + letter + " »)."));
                else
                    result.Add(C("BitLocker " + letter, HealthLevel.Unknown, letter + " est chiffré mais la protection est suspendue" + (conversion == 2 ? " (chiffrement en cours)" : "") + ".",
                        "Normal juste après une mise à jour du BIOS ; sinon, la reprendre dans « Gérer BitLocker » une fois l'intervention finie."));
            }
            return result;
        }

        static bool KeyExists(string path)
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(path)) return k != null; } catch { return false; }
        }

        // ---------- Rapport d'intervention ----------

        static string E(string s) => WebUtility.HtmlEncode(s ?? "");

        void Export()
        {
            try
            {
                string logo = "";
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Rsolve.logo-clair.png"))
                    if (s != null) { var ms = new MemoryStream(); s.CopyTo(ms); logo = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()); }

                var client = _client.Text.Trim();
                var sb = new StringBuilder();
                sb.Append(@"<!DOCTYPE html><html lang=""fr""><head><meta charset=""utf-8""><title>Rapport d'intervention</title><style>
body{font-family:'Segoe UI',Inter,Arial,sans-serif;color:#0F2A44;background:#fff;margin:0;padding:40px}
.wrap{max-width:860px;margin:0 auto} header{display:flex;justify-content:space-between;align-items:flex-end;border-bottom:2px solid #14B8A6;padding-bottom:14px;margin-bottom:22px}
header img{height:44px} h1{font-size:22px;margin:0 0 4px} .sub{color:#5B7189;font-size:13px}
h2{font-size:16px;margin:26px 0 10px} table{width:100%;border-collapse:collapse;font-size:13.5px}
td{padding:8px 10px;border-bottom:1px solid #E8EEF3;vertical-align:top} td.s{width:110px}
.b{display:inline-block;padding:2px 10px;border-radius:10px;font-size:12px;font-weight:600}
.good{background:#D5F5EF;color:#085041}.caution{background:#FFF3D6;color:#7A5200}.bad{background:#FDE2E2;color:#8A1F1F}.info{background:#E8EEF3;color:#0F2A44}
ul{margin:0;padding-left:20px;font-size:14px;line-height:1.7} footer{margin-top:40px;color:#8CA3BA;font-size:12px;text-align:center}
@media print{body{padding:0}}
</style></head><body><div class=""wrap"">");
                sb.Append("<header><div><h1>Rapport d'intervention</h1><div class=\"sub\">")
                  .Append(client.Length > 0 ? "Client : " + E(client) + " · " : "")
                  .Append(DateTime.Now.ToString("dd/MM/yyyy")).Append("</div></div>");
                if (logo.Length > 0) sb.Append("<img src=\"").Append(logo).Append("\" alt=\"Rsolve\">");
                sb.Append("</header>");
                sb.Append("<div class=\"sub\">").Append(E(_pcLine)).Append("</div>");

                var notes = _notes.Lines.Where(l => l.Trim().Length > 0).ToList();
                if (notes.Count > 0)
                {
                    sb.Append("<h2>Ce qui a été fait</h2><ul>");
                    foreach (var n in notes) sb.Append("<li>").Append(E(n.Trim().TrimStart('-', '•', '*').Trim())).Append("</li>");
                    sb.Append("</ul>");
                }

                var done = InterventionLog.All();
                if (done.Count > 0)
                {
                    sb.Append("<h2>Tests et opérations réalisés</h2><table>");
                    foreach (var e in done)
                    {
                        var cls = e.Level == HealthLevel.Good ? "good" : e.Level == HealthLevel.Caution ? "caution" : e.Level == HealthLevel.Bad ? "bad" : "info";
                        var lbl = e.Level == HealthLevel.Good ? "OK" : e.Level == HealthLevel.Caution ? "À noter" : e.Level == HealthLevel.Bad ? "Problème" : "Info";
                        sb.Append("<tr><td class=\"s\"><span class=\"b ").Append(cls).Append("\">").Append(lbl).Append("</span></td><td><b>").Append(E(e.Area))
                          .Append("</b> <span class=\"sub\">").Append(e.Time.ToString("HH:mm")).Append("</span><br>").Append(E(e.Text)).Append("</td></tr>");
                    }
                    sb.Append("</table>");
                }

                sb.Append("<h2>État du PC</h2><table>");
                foreach (var c in _checks)
                {
                    var cls = c.Level == HealthLevel.Good ? "good" : c.Level == HealthLevel.Caution ? "caution" : c.Level == HealthLevel.Bad ? "bad" : "info";
                    var lbl = c.Level == HealthLevel.Good ? "OK" : c.Level == HealthLevel.Caution ? "À surveiller" : c.Level == HealthLevel.Bad ? "À traiter" : "Info";
                    sb.Append("<tr><td class=\"s\"><span class=\"b ").Append(cls).Append("\">").Append(lbl).Append("</span></td><td><b>").Append(E(c.Area))
                      .Append("</b><br>").Append(E(c.Text)).Append(string.IsNullOrEmpty(c.Advice) ? "" : "<br><span class=\"sub\">" + E(c.Advice) + "</span>").Append("</td></tr>");
                }
                sb.Append("</table><footer>Rsolve · Votre informatique, résolue</footer></div></body></html>");

                var file = Path.Combine(Env.DataDir("Rapports"), "Intervention_" + Env.SafeFileName(client.Length > 0 ? client : Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".html");
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
                Runner.Open(file);
            }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(), "Rapport impossible : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
