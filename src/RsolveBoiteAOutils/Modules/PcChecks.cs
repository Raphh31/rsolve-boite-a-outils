using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using Rsolve.Core;
using Rsolve.Disks;

namespace Rsolve.Modules
{
    /// <summary>
    /// Les vérifications du PC, une méthode par point : le Bilan les enchaîne toutes, les scénarios
    /// en reprennent une partie. Chaque méthode est autonome et ne lève pas d'erreur (au pire, rien n'est ajouté).
    /// </summary>
    public static class PcChecks
    {
        static Check C(string area, HealthLevel level, string text, string advice = "") => Check.Of(area, level, text, advice);

        static string WindowsDrive
        {
            get
            {
                var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";
                return root.Length >= 2 && root[1] == ':' ? root.Substring(0, 2).ToUpperInvariant() : "C:";
            }
        }

        /// <summary>
        /// Le bilan complet, dans l'ordre d'affichage d'origine. Les points sont vérifiés en parallèle (WMI et le journal de
        /// Windows répondent lentement) ; un point qui ne répond pas en une minute est signalé et n'arrête pas les autres.
        /// </summary>
        public static List<Check> All(out string pcLine, Action<int, int, List<Check>> progress = null)
        {
            // Les capteurs démarrent tout de suite : ils ont le temps de s'initialiser pendant le reste du bilan
            if (!Env.IsWinPE) { try { Perf.HardwareMonitor.Start(); } catch { } }
            var line = "";
            var steps = new List<(string area, Func<IEnumerable<Check>> run)>();
            void One(string area, Func<Check> f) => steps.Add((area, () => { var c = f(); return c == null ? new Check[0] : new[] { c }; }));
            void Many(string area, Func<IEnumerable<Check>> f) => steps.Add((area, f));

            steps.Add(("PC", () => { line = PcLine(); return new Check[0]; }));
            if (!Env.IsWinPE)
            {
                One("Mémoire", Memory);
                One("Redémarrage", () => Uptime() is Check u && u.Level != HealthLevel.Good ? u : null);
            }
            Many("Disques", () => Disks(null));
            Many("Espace libre", FreeSpace);
            if (!Env.IsWinPE)
            {
                One("Activation", Activation);
                Many("Antivirus", Antivirus);
                One("Mises à jour Windows", LastUpdate);
                One("Redémarrage", RebootPending);
                One("TPM et démarrage sécurisé", TpmAndSecureBoot);
                One("Certificats Secure Boot", SecureBootCertificates);
                One("Démarrage", () => Startup() is Check s && s.Level != HealthLevel.Good ? s : null);
                One("Plantages (30 jours)", Crashes);
                One("Version de Windows", WindowsSupport);
                One("Pilotes", Drivers);
                One("Températures au repos", Temperatures);
            }
            Many("BitLocker", BitLocker);
            if (!Env.IsWinPE) One("Points de restauration", RestorePoints);
            One("Batterie", Battery);

            var results = new List<Check>[steps.Count];
            int done = 0;
            using (var slots = new System.Threading.SemaphoreSlim(4))
            {
                var tasks = steps.Select((step, i) => System.Threading.Tasks.Task.Run(() =>
                {
                    slots.Wait();
                    try
                    {
                        var t = System.Threading.Tasks.Task.Run(() => (step.run() ?? new Check[0]).ToList());
                        try
                        {
                            results[i] = t.Wait(60000) ? t.Result
                                : new List<Check> { C(step.area, HealthLevel.Unknown, "Vérification trop longue : Windows n'a pas répondu en une minute.") };
                        }
                        catch { results[i] = new List<Check>(); }   // point non lisible sur ce PC : on continue sans lui
                    }
                    finally { slots.Release(); }
                    var n = System.Threading.Interlocked.Increment(ref done);
                    try { progress?.Invoke(n, steps.Count, results.Where(r => r != null).SelectMany(r => r).ToList()); } catch { }
                })).ToArray();
                System.Threading.Tasks.Task.WaitAll(tasks);
            }
            pcLine = line;
            return results.SelectMany(r => r).ToList();
        }

        // ---------- Identité ----------

        /// <summary>« NOM-PC · Fabricant Modèle · Processeur · 16 Go de RAM · Windows 11 Famille (build 26100) »</summary>
        public static string PcLine()
        {
            var line = Env.IsWinPE ? "" : Environment.MachineName;
            try
            {
                var os = Wmi.Query("SELECT Caption, BuildNumber FROM Win32_OperatingSystem").FirstOrDefault();
                var cs = Wmi.Query("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
                var cpu = Wmi.Query("SELECT Name FROM Win32_Processor").FirstOrDefault();
                var ram = cs != null ? Wmi.Long(cs, "TotalPhysicalMemory") ?? 0 : 0;
                var parts = new List<string>();
                if (line.Length > 0) parts.Add(line);
                if (cs != null) parts.Add((Wmi.Str(cs, "Manufacturer") + " " + Wmi.Str(cs, "Model")).Trim());
                if (cpu != null) parts.Add(Wmi.Str(cpu, "Name"));
                if (ram > 0) parts.Add(Fmt.Size(ram, false) + " de RAM");
                if (os != null && !Env.IsWinPE) parts.Add(Wmi.Str(os, "Caption").Replace("Microsoft ", "") + " (build " + Wmi.Str(os, "BuildNumber") + ")");
                line = string.Join("  ·  ", parts.Where(p => p.Length > 0));
            }
            catch { }
            return line;
        }

        // ---------- Mémoire, processeur, alimentation ----------

        public static Check Memory()
        {
            var cs = Wmi.Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
            var ram = cs != null ? Wmi.Long(cs, "TotalPhysicalMemory") ?? 0 : 0;
            if (ram <= 0) return null;
            return ram / 1073741824.0 < 7.5
                ? C("Mémoire", HealthLevel.Caution, Fmt.Size(ram, false) + " de RAM : un peu juste pour Windows 11 et un navigateur moderne.", "Passer à 16 Go si la carte mère le permet.")
                : C("Mémoire", HealthLevel.Good, Fmt.Size(ram, false) + " de RAM.");
        }

        /// <summary>Mémoire occupée en ce moment (au calme, plus de 85 % veut dire que le PC manque de RAM ou qu'un programme en abuse).</summary>
        public static Check MemoryInUse()
        {
            var os = Wmi.Query("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem").FirstOrDefault();
            var total = Wmi.Long(os, "TotalVisibleMemorySize") ?? 0;
            var free = Wmi.Long(os, "FreePhysicalMemory") ?? 0;
            if (total <= 0) return null;
            var used = (int)Math.Round(100.0 * (total - free) / total);
            var top = Process.GetProcesses().Select(p => { try { return (name: p.ProcessName, ws: p.WorkingSet64); } catch { return (name: "", ws: 0L); } finally { p.Dispose(); } })
                .Where(p => p.name.Length > 0).GroupBy(p => p.name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (name: g.Key, ws: g.Sum(x => x.ws))).OrderByDescending(x => x.ws).Take(3).ToList();
            var detail = top.Count > 0 ? " Les plus gros : " + string.Join(", ", top.Select(t => t.name + " (" + Fmt.Size(t.ws, false) + ")")) + "." : "";
            return used >= 85
                ? C("Mémoire utilisée", HealthLevel.Caution, used + " % de la mémoire est déjà occupée." + detail, "Fermer ou désinstaller ce qui consomme sans raison ; sinon ajouter de la RAM.")
                : C("Mémoire utilisée", HealthLevel.Good, used + " % de la mémoire occupée." + detail);
        }

        /// <summary>Charge du processeur mesurée pendant 3 secondes et programmes qui l'occupent.</summary>
        public static Check ProcessorAtRest()
        {
            var cores = Math.Max(1, Environment.ProcessorCount);
            var before = Snapshot();
            var sw = Stopwatch.StartNew();
            System.Threading.Thread.Sleep(3000);
            var after = Snapshot();
            var elapsed = sw.Elapsed.TotalMilliseconds * cores;
            var usage = after.Where(kv => before.ContainsKey(kv.Key))
                .Select(kv => (name: kv.Value.name, ms: (kv.Value.cpu - before[kv.Key].cpu).TotalMilliseconds))
                .Where(x => x.ms > 0 && !x.name.Equals("Idle", StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (name: g.Key, pct: 100.0 * g.Sum(x => x.ms) / elapsed))
                .OrderByDescending(x => x.pct).ToList();
            var total = (int)Math.Round(Math.Min(100, usage.Sum(x => x.pct)));
            var top = usage.Where(x => x.pct >= 1).Take(3).ToList();
            var detail = top.Count > 0 ? " Surtout : " + string.Join(", ", top.Select(t => t.name + " " + t.pct.ToString("0") + " %")) + "." : "";
            return total >= 25
                ? C("Processeur au repos", HealthLevel.Caution, "Processeur occupé à " + total + " % alors que personne ne s'en sert." + detail,
                    "Vérifier ces programmes (mises à jour, indexation, antivirus en analyse, logiciel inutile ou indésirable).")
                : C("Processeur au repos", HealthLevel.Good, "Processeur occupé à " + total + " % au repos." + detail);
        }

        static Dictionary<int, (string name, TimeSpan cpu)> Snapshot()
        {
            var d = new Dictionary<int, (string, TimeSpan)>();
            foreach (var p in Process.GetProcesses())
            {
                try { d[p.Id] = (p.ProcessName, p.TotalProcessorTime); } catch { }   // processus protégés : ignorés
                finally { p.Dispose(); }
            }
            return d;
        }

        /// <summary>Mode d'alimentation : « Économie d'énergie » bride le processeur.</summary>
        public static Check PowerPlan()
        {
            var output = Runner.Capture(Runner.Sys("powercfg.exe"), "/getactivescheme", 15000);
            var low = output.ToLowerInvariant();
            if (low.Contains("a1841308-3541-4fab-bc81-f71556f20b4a"))
                return C("Mode d'alimentation", HealthLevel.Caution, "Le PC est en mode « Économie d'énergie » : le processeur est volontairement ralenti.",
                    "Passer en mode « Utilisation normale » (Panneau de configuration > Options d'alimentation).");
            var name = System.Text.RegularExpressions.Regex.Match(output, @"\(([^)]+)\)").Groups[1].Value.Trim();
            return C("Mode d'alimentation", HealthLevel.Good, name.Length > 0 ? "Mode « " + name + " »." : "Mode d'alimentation normal.");
        }

        public static Check Uptime()
        {
            var os = Wmi.Query("SELECT LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
            var boot = Wmi.Str(os, "LastBootUpTime");
            if (boot.Length < 14 || !DateTime.TryParseExact(boot.Substring(0, 14), "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var b)) return null;
            var days = (DateTime.Now - b).TotalDays;
            return days > 7
                ? C("Redémarrage", HealthLevel.Caution, "Allumé sans redémarrer depuis " + (int)days + " jours (la mise en veille rapide ne compte pas).", "Redémarrer de temps en temps règle beaucoup de lenteurs.")
                : C("Redémarrage", HealthLevel.Good, "Dernier redémarrage il y a " + (days < 1 ? "moins d'un jour" : (int)days + " jour(s)") + ".");
        }

        // ---------- Disques ----------

        public static List<Check> Disks(List<DiskInfo> scanned)
        {
            var list = new List<Check>();
            try
            {
                foreach (var d in (scanned ?? DiskScanner.Scan(null)).Where(x => !x.IsRemovable))
                {
                    var txt = d.Title + " (" + d.Kind + ", " + Fmt.Size(d.Size) + ") : " + (d.Level == HealthLevel.Unknown ? "santé inconnue" : "santé " + d.Health + " %")
                              + (d.TemperatureC.HasValue ? ", " + d.TemperatureC + " °C" : "");
                    var advice = d.FirmwareWarning.Length > 0 ? d.FirmwareWarning + " " + d.Advice.FirstOrDefault()
                        : d.Problems.FirstOrDefault() ?? (d.Level == HealthLevel.Bad ? "Sauvegarder les données et remplacer le disque." : "");
                    list.Add(C("Disque", d.Level, txt, advice));
                }
            }
            catch (Exception ex) { list.Add(C("Disque", HealthLevel.Unknown, "Lecture impossible : " + ex.Message)); }
            return list;
        }

        /// <summary>Windows installé sur un disque dur mécanique : première cause de lenteur sur les PC de plus de 5 ans.</summary>
        public static Check SystemDiskType(List<DiskInfo> scanned)
        {
            var drive = WindowsDrive;
            var d = (scanned ?? DiskScanner.Scan(null)).FirstOrDefault(x => x.Volumes.Any(v => string.Equals(v.Letter.TrimEnd('\\'), drive, StringComparison.OrdinalIgnoreCase)));
            if (d == null) return null;
            if (d.IsHdd)
                return C("Disque de Windows", HealthLevel.Caution, "Windows est installé sur un disque dur mécanique (" + d.Title + ").",
                    "Le remplacer par un SSD (clonage avec le module Image et clonage) : démarrage et ouverture des logiciels 3 à 5 fois plus rapides.");
            return C("Disque de Windows", HealthLevel.Good, "Windows est sur un " + d.Kind + " (" + d.Title + ").");
        }

        public static List<Check> FreeSpace()
        {
            var list = new List<Check>();
            foreach (var drive in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed && !(Env.IsWinPE && x.Name.StartsWith("X", StringComparison.OrdinalIgnoreCase))))
            {
                try
                {
                    if (drive.TotalSize < 2L * 1024 * 1024 * 1024) continue;
                    var free = (double)drive.AvailableFreeSpace / drive.TotalSize;
                    var level = free < 0.08 ? HealthLevel.Bad : free < 0.15 ? HealthLevel.Caution : HealthLevel.Good;
                    list.Add(C("Espace " + drive.Name.TrimEnd('\\'), level, Fmt.Size(drive.AvailableFreeSpace) + " libres sur " + Fmt.Size(drive.TotalSize) + " (" + (int)(free * 100) + " %).",
                        level == HealthLevel.Good ? "" : "Module Nettoyage, puis déplacer photos et vidéos sur un disque externe."));
                }
                catch { }
            }
            return list;
        }

        // ---------- Windows ----------

        public static Check Activation()
        {
            var prod = Wmi.Query("SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL").FirstOrDefault();
            var st = prod != null ? Wmi.Long(prod, "LicenseStatus") ?? 0 : 0;
            return st == 1 ? C("Activation", HealthLevel.Good, "Windows est activé.")
                : C("Activation", HealthLevel.Caution, "Windows n'est pas activé.", "Module Système : la clé du BIOS permet souvent de le réactiver.");
        }

        /// <summary>Antivirus déclarés au Centre de sécurité : aucun actif, pas à jour, ou plusieurs en même temps.</summary>
        public static List<Check> Antivirus()
        {
            var list = new List<Check>();
            var avs = Wmi.Query("SELECT displayName, productState FROM AntiVirusProduct", @"root\SecurityCenter2");
            var active = avs.Where(a => (((Wmi.Long(a, "productState") ?? 0) >> 12) & 0xF) == 1).ToList();
            foreach (var av in active)
            {
                var state = Wmi.Long(av, "productState") ?? 0;
                bool upToDate = ((state >> 4) & 0xF) == 0;
                var name = Wmi.Str(av, "displayName");
                list.Add(upToDate ? C("Antivirus", HealthLevel.Good, name + " actif et à jour.")
                    : C("Antivirus", HealthLevel.Caution, name + " actif mais pas à jour.", "Mettre à jour les signatures (Réparations > Analyse antivirus)."));
            }
            if (active.Count == 0)
                list.Add(C("Antivirus", HealthLevel.Bad, avs.Count == 0 ? "Aucun antivirus détecté."
                    : "Aucun antivirus actif (" + string.Join(", ", avs.Select(a => Wmi.Str(a, "displayName")).Where(n => n.Length > 0).Distinct()) + " : coupé ou abonnement expiré).",
                    "Désinstaller l'antivirus expiré s'il y en a un, puis réactiver Microsoft Defender dans Sécurité Windows."));
            else if (active.Count > 1)
                list.Add(C("Antivirus en double", HealthLevel.Caution, active.Count + " antivirus actifs en même temps (" + string.Join(", ", active.Select(a => Wmi.Str(a, "displayName"))) + ").",
                    "Deux antivirus se gênent et ralentissent le PC : en garder un seul (Microsoft Defender suffit pour un particulier)."));
            return list;
        }

        public static Check LastUpdate()
        {
            DateTime last = DateTime.MinValue;
            foreach (var q in Wmi.Query("SELECT InstalledOn FROM Win32_QuickFixEngineering"))
                if (DateTime.TryParse(Wmi.Str(q, "InstalledOn"), System.Globalization.CultureInfo.GetCultureInfo("en-US"), System.Globalization.DateTimeStyles.None, out var d) && d > last && d <= DateTime.Now)
                    last = d;
            if (last == DateTime.MinValue) return null;
            var days = (DateTime.Now - last).TotalDays;
            return days > 60
                ? C("Mises à jour Windows", HealthLevel.Caution, "Dernière mise à jour installée il y a " + (int)days + " jours.", "Lancer Windows Update (ou Réparations > Réinitialiser Windows Update si bloqué).")
                : C("Mises à jour Windows", HealthLevel.Good, "Dernière mise à jour il y a " + (int)days + " jours.");
        }

        public static bool IsRebootPending()
            => KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")
               || KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");

        public static Check RebootPending()
            => IsRebootPending() ? C("Redémarrage", HealthLevel.Caution, "Un redémarrage est en attente pour finir des mises à jour.") : null;

        public static Check TpmAndSecureBoot()
        {
            bool tpm = false, secure = false;
            try { tpm = Wmi.Query("SELECT IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm", @"root\cimv2\Security\MicrosoftTpm").Any(t => Wmi.Str(t, "IsEnabled_InitialValue") == "True"); } catch { }
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                secure = k?.GetValue("UEFISecureBootEnabled") is int v && v == 1;
            return C("TPM et démarrage sécurisé", tpm && secure ? HealthLevel.Good : HealthLevel.Unknown,
                "TPM " + (tpm ? "actif" : "absent ou désactivé") + ", démarrage sécurisé " + (secure ? "actif" : "désactivé") + ".",
                tpm && secure ? "" : "Nécessaires pour Windows 11 : à activer dans le BIOS (fTPM / PTT, Secure Boot).");
        }

        /// <summary>
        /// Certificats du démarrage sécurisé : ceux de 2011 expirent à partir de juin 2026, Windows Update les remplace par
        /// ceux de 2023. État écrit par Windows dans UEFICA2023Status (« Updated » quand tout est fait). Le PC démarre
        /// toujours sans eux, mais ne reçoit plus les corrections de sécurité du démarrage.
        /// </summary>
        public static Check SecureBootCertificates()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                if (!(k?.GetValue("UEFISecureBootEnabled") is int v && v == 1)) return null;   // démarrage sécurisé coupé : sans objet
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\Servicing"))
            {
                var status = k?.GetValue("UEFICA2023Status") as string ?? "";
                var error = k?.GetValue("UEFICA2023Error") is int e && e != 0;
                if (status.Equals("Updated", StringComparison.OrdinalIgnoreCase))
                    return C("Certificats Secure Boot", HealthLevel.Good, "Certificats de démarrage 2023 installés.");
                if (status.Equals("InProgress", StringComparison.OrdinalIgnoreCase) && !error)
                    return C("Certificats Secure Boot", HealthLevel.Unknown, "Remplacement des certificats de démarrage en cours.", "Se termine tout seul avec Windows Update et un ou deux redémarrages.");
                return C("Certificats Secure Boot", HealthLevel.Caution,
                    "Les certificats de démarrage de 2011 (qui expirent depuis juin 2026) ne sont pas encore remplacés" + (error ? " : Windows a rencontré une erreur" : "") + ".",
                    error ? "Mettre à jour le BIOS depuis le site du fabricant, puis relancer Windows Update." : "Installer toutes les mises à jour de Windows et redémarrer. Le PC marche en attendant.");
            }
        }

        /// <summary>Programmes activés au démarrage (registre et dossiers Démarrage, comme le Gestionnaire des tâches).</summary>
        public static Check Startup()
        {
            var on = StartupModule.ReadAll().Where(e => e.Enabled).ToList();
            var n = on.Count;
            return n > 12
                ? C("Démarrage", HealthLevel.Caution, n + " programmes se lancent au démarrage.", "Module Démarrage : désactiver ce qui ne sert pas, le PC démarrera plus vite.")
                : C("Démarrage", HealthLevel.Good, n + " programme(s) se lancent au démarrage" + (n > 0 ? " (" + string.Join(", ", on.Take(5).Select(e => e.Name)) + (n > 5 ? "…" : "") + ")" : "") + ".");
        }

        public static Check Crashes()
        {
            int bsod = 0, power = 0, bad = 0, slow = 0, usb = 0;
            // Erreurs disque : une clé ou un disque USB débranché trop vite en crée aussi, il ne faut pas accuser le disque du PC
            var inside = new HashSet<int>();
            try
            {
                foreach (var d in Wmi.Query("SELECT Index, InterfaceType FROM Win32_DiskDrive"))
                    if (!Wmi.Str(d, "InterfaceType").Equals("USB", StringComparison.OrdinalIgnoreCase)) inside.Add((int)(Wmi.Long(d, "Index") ?? -1));
            }
            catch { }
            var q = new EventLogQuery("System", PathType.LogName,
                "*[System[(EventID=41 or EventID=1001 or EventID=7 or EventID=153) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]");
            using (var reader = new EventLogReader(q))
                for (var r = reader.ReadEvent(); r != null; r = reader.ReadEvent())
                    using (r)
                    {
                        var src = r.ProviderName ?? "";
                        if (r.Id == 41 && src.Contains("Kernel-Power")) power++;
                        else if (r.Id == 1001 && (src.Contains("WER-SystemErrorReporting") || src == "BugCheck")) bsod++;
                        else if (src == "disk")
                        {
                            string dev = "";
                            try { dev = r.Properties.Count > 0 ? r.Properties[0].Value as string ?? "" : ""; } catch { }
                            var m = System.Text.RegularExpressions.Regex.Match(dev, @"Harddisk(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (m.Success && inside.Count > 0 && !inside.Contains(int.Parse(m.Groups[1].Value))) usb++;
                            else if (r.Id == 7) bad++;
                            else slow++;
                        }
                    }
            var level = bsod > 2 || bad > 0 || slow >= 10 ? HealthLevel.Bad : bsod > 0 || power > 2 || slow > 0 ? HealthLevel.Caution : HealthLevel.Good;
            var parts = new List<string> { bsod == 0 ? "aucun écran bleu" : bsod + " écran(s) bleu(s)", power == 0 ? "aucun arrêt brutal" : power + " arrêt(s) brutal(aux)" };
            if (bad > 0) parts.Add(bad + " secteur(s) illisible(s) sur un disque du PC");
            if (slow > 0) parts.Add(slow + " lecture(s) ou écriture(s) recommencée(s) sur un disque du PC");
            if (usb > 0) parts.Add(usb + " erreur(s) sur un disque USB (souvent débranché trop vite)");
            if (bad + slow + usb == 0) parts.Add("aucune erreur disque");
            var text = string.Join(", ", parts);
            return C("Plantages (30 jours)", level, char.ToUpper(text[0]) + text.Substring(1) + ".",
                level == HealthLevel.Good ? "" : (bad + slow > 0 ? "Sauvegarder les données, puis contrôler le disque et son câble. " : "") + "Module Plantages pour le détail et les pistes.");
        }

        /// <summary>
        /// Version de Windows encore mise à jour par Microsoft ? Dates des éditions grand public (Famille, Pro).
        /// Sources : cycle de vie Microsoft (Windows 11 24H2 Famille/Pro arrêté le 13 octobre 2026, 25H2 jusqu'au
        /// 12 octobre 2027, 26H2 jusqu'au 10 octobre 2028 ; Windows 10 arrêté le 14 octobre 2025, ESU gratuites
        /// pour les particuliers jusqu'en octobre 2027).
        /// </summary>
        public static Check WindowsSupport()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (k == null) return null;
                int.TryParse(k.GetValue("CurrentBuild") as string ?? "", out var build);
                var display = k.GetValue("DisplayVersion") as string ?? "";
                var edition = k.GetValue("EditionID") as string ?? "";
                var now = DateTime.Now;
                var name = "";
                try { name = Wmi.Str(Wmi.Query("SELECT Caption FROM Win32_OperatingSystem").FirstOrDefault(), "Caption").Replace("Microsoft ", ""); } catch { }
                if ((k.GetValue("InstallationType") as string ?? "").StartsWith("Server", StringComparison.OrdinalIgnoreCase))
                    return C("Version de Windows", HealthLevel.Unknown, name + " (build " + build + ") : version serveur, dates de support à vérifier chez Microsoft.");
                if (build > 0 && build < 10240)
                    return C("Version de Windows", HealthLevel.Bad, (name.Length > 0 ? name : "Cette version de Windows") + " ne reçoit plus aucune mise à jour de sécurité depuis des années.",
                        "À remplacer par Windows 11 si le PC est compatible, sinon par un PC plus récent ou un Linux léger. En attendant, éviter la banque et les mots de passe dessus.");
                var ltsc = edition.IndexOf("EnterpriseS", StringComparison.OrdinalIgnoreCase) >= 0;
                if (ltsc)
                    return C("Version de Windows", HealthLevel.Unknown, name + " : version LTSC, suivie plus longtemps que les autres (dates à vérifier chez Microsoft).");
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

        /// <summary>Périphériques sans pilote ou en erreur.</summary>
        public static Check Drivers()
        {
            var missing = RsolvePilotes.Services.MissingDeviceService.GetMissing();
            return missing.Count > 0
                ? C("Pilotes", HealthLevel.Caution, missing.Count + " périphérique(s) sans pilote ou en erreur : " + string.Join(", ", missing.Take(3).Select(m => m.Name)) + (missing.Count > 3 ? "…" : "") + ".",
                    "Réparer > Périphérique disparu (diagnostic et réparation en un clic), ou module Pilotes.")
                : C("Pilotes", HealthLevel.Good, "Tous les périphériques ont un pilote qui fonctionne.");
        }

        /// <summary>Températures au repos (les capteurs doivent avoir été démarrés : on attend au plus 6 secondes).</summary>
        public static Check Temperatures()
        {
            try { Perf.HardwareMonitor.Start(); } catch { }
            for (int i = 0; i < 24 && Perf.HardwareMonitor.Last == null && !Perf.HardwareMonitor.Failed; i++) System.Threading.Thread.Sleep(250);
            var k = Perf.HardwareMonitor.Last?.Key;
            if (k == null) return null;
            // Un capteur absent (machine virtuelle, PawnIO pas installé) répond souvent 0 : ce n'est pas une température
            var cpu = k.CpuTemp > 5 && k.CpuTemp < 130 ? k.CpuTemp : null;
            var gpu = k.GpuTemp > 5 && k.GpuTemp < 130 ? k.GpuTemp : null;
            if (!cpu.HasValue && !gpu.HasValue) return null;
            var hot = cpu >= 80 || gpu >= 80;
            var warm = cpu >= 65 || gpu >= 65;
            var t = (cpu.HasValue ? "Processeur " + cpu.Value.ToString("0") + " °C" : "") + (cpu.HasValue && gpu.HasValue ? ", " : "")
                    + (gpu.HasValue ? (cpu.HasValue ? "carte" : "Carte") + " graphique " + gpu.Value.ToString("0") + " °C" : "");
            return C("Températures au repos", hot ? HealthLevel.Bad : warm ? HealthLevel.Caution : HealthLevel.Good, t + ".",
                hot || warm ? "Chaud pour un PC au calme : dépoussiérer, vérifier les ventilateurs, puis le Test de chauffe du module Performances." : "");
        }

        /// <summary>État BitLocker des lecteurs (chiffrement, protection, verrouillage dans WinPE).</summary>
        public static List<Check> BitLocker()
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

        public static Check RestorePoints()
        {
            var last = RsolvePilotes.Services.BackupService.LastRestorePoint();
            return last.HasValue
                ? C("Points de restauration", HealthLevel.Good, "Dernier point de restauration le " + last.Value.ToString("dd/MM/yyyy à HH:mm") + ".")
                : C("Points de restauration", HealthLevel.Caution, "Aucun point de restauration (ou protection du système désactivée).",
                    "Réparations > Créer un point de restauration, avant d'installer des pilotes ou de désinstaller des logiciels.");
        }

        public static Check Battery()
        {
            System.Management.ManagementBaseObject bat, full;
            try
            {
                bat = Wmi.Query("SELECT DesignedCapacity FROM BatteryStaticData", @"root\wmi").FirstOrDefault();
                full = Wmi.Query("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", @"root\wmi").FirstOrDefault();
            }
            catch (System.Management.ManagementException) { return null; }   // PC fixe : ces classes n'existent pas sans batterie
            if (bat == null || full == null) return null;
            var design = Wmi.Long(bat, "DesignedCapacity") ?? 0;
            var now = Wmi.Long(full, "FullChargedCapacity") ?? 0;
            if (design <= 0 || now <= 0) return null;
            var pct = (int)Math.Min(100, 100.0 * now / design);
            return C("Batterie", pct < 60 ? HealthLevel.Bad : pct < 80 ? HealthLevel.Caution : HealthLevel.Good,
                pct + " % de sa capacité d'origine.", pct < 60 ? "Batterie à remplacer." : "");
        }

        static bool KeyExists(string path)
        {
            try { using (var k = Registry.LocalMachine.OpenSubKey(path)) return k != null; } catch { return false; }
        }
    }
}
