using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.Modules;
using Rsolve.UI;
using RsolvePilotes.Services;

namespace Rsolve
{
    /// <summary>
    /// Auto-test sur un vrai Windows : « RsolveBoiteAOutils.exe --autotest resultat.txt ».
    /// Lance toutes les LECTURES de l'appli (bilan, disques, partitions, pilotes, son, fiche du PC, rapports)
    /// et construit chaque écran, sans jamais rien modifier sur le PC : pas d'installation, pas d'écriture disque
    /// hors du dossier de l'appli. Utilisé par GitHub (verif.yml) à chaque modification, et utilisable sur un PC
    /// de test. Code de sortie : nombre d'échecs.
    /// </summary>
    static class SelfTest
    {
        static readonly StringBuilder Out = new StringBuilder();
        static int _failed, _warned, _ok;

        public static int Run(string outFile)
        {
            Line("Rsolve Boîte à outils " + Application.ProductVersion + " : auto-test du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
            Line("Windows " + Environment.OSVersion.Version + (Env.IsWinPE ? " (WinPE)" : "") + ", " + (Environment.Is64BitOperatingSystem ? "64" : "32") + " bits");
            Line("");

            Test("Dossier de données", () => Env.DataDir("Config"));
            Test("WMI", () => Wmi.Query("SELECT Caption FROM Win32_OperatingSystem").Count + " réponse(s)");
            Test("Identité du PC", () => ClientFiles.Current.Label + " → dossier " + ClientFiles.Current.Id);
            Test("Protection des fiches clients", () => { var p = ClientFiles.CheckProtection(); return p.Drive + " amovible=" + p.Removable + " chiffré=" + p.Encrypted; });
            Test("Historique des passages", () => ClientFiles.History(ClientFiles.Current).Count + " passage(s)");

            // Bilan : chaque point séparément (le Bilan cache les erreurs pour rester lisible, ici on les veut)
            List<DiskInfo> disks = null;
            Test("Disques (SMART, NVMe)", () => { disks = DiskScanner.Scan(null); return disks.Count + " disque(s) : " + string.Join(", ", disks.Select(d => d.Model)); }, 120);
            Test("Partitions", () => PartitionService.Read().Count + " disque(s) lus");
            Test("Bilan : disques", () => Describe(PcChecks.Disks(disks)));
            foreach (var m in typeof(PcChecks).GetMethods(BindingFlags.Public | BindingFlags.Static)
                         .Where(m => m.GetParameters().Length == 0 && (m.ReturnType == typeof(Check) || typeof(IEnumerable<Check>).IsAssignableFrom(m.ReturnType)))
                         // Dans WinPE, seulement les points que le Bilan y vérifie
                         .Where(m => !Env.IsWinPE || new[] { "Disks", "FreeSpace", "BitLocker", "Battery" }.Contains(m.Name))
                         .OrderBy(m => m.Name))
            {
                var method = m;
                Test("Bilan : " + method.Name, () => Describe(method.Invoke(null, null)), 60);
            }
            Test("Bilan complet", () => { var all = PcChecks.All(out var pc); return all.Count + " point(s) · " + Check.Headline(all) + " · " + pc; }, 180);

            // Pilotes et périphériques (modules absents de WinPE)
            if (!Env.IsWinPE) Test("Pilotes installés", () => InstalledDriverService.GetAll().Count + " pilote(s)");
            if (!Env.IsWinPE) Test("Périphériques sans pilote", () => MissingDeviceService.GetMissing().Count + " périphérique(s)");
            foreach (DeviceKind k in Env.IsWinPE ? new DeviceKind[0] : Enum.GetValues(typeof(DeviceKind)))
            {
                var kind = k;
                Test("Diagnostic : " + DeviceRules.Label(kind), () => { var d = DeviceRepairService.Diagnose(kind); return (d.Ok ? "OK" : "problème") + ", " + d.Devices.Count + " périphérique(s)"; }, 90);
            }
            if (!Env.IsWinPE) Test("Garde-fou pilotes : sorties son", () => DriverGuard.ActiveOutputs() + " sortie(s) active(s)");
            if (!Env.IsWinPE) Test("Garde-fou pilotes : état d'un périphérique", () =>
            {
                var d = InstalledDriverService.GetAll().FirstOrDefault(x => x.DeviceId.Length > 0);
                if (d == null) return "aucun périphérique";
                var s = DriverGuard.Take(d.DeviceId);
                if (s == null) throw new Exception("état illisible pour " + d.DeviceName);
                return d.DeviceName + " : présent=" + s.Present + ", code " + s.Problem + ", " + s.Inf + " " + s.Version;
            });
            Test("Infos système (Pilotes)", () => { var s = SystemInfoService.Get(); return s.ComputerName + " · " + s.Cpu; });

            // Sauvegarde, démarrage, logiciels (lecture seule)
            Test("Sauvegarde : Windows trouvés", () => string.Join(", ", BackupJob.FindWindows()));
            Test("Sauvegarde : comptes", () =>
            {
                var root = BackupJob.FindWindows().FirstOrDefault();
                if (root == null) return "aucun Windows";
                var p = BackupJob.ProfilesOf(root);
                return string.Join(", ", p) + " · dossiers hors emplacements : " + BackupJob.UnusualFolders(root, p).Count;
            });
            Test("Logiciels installés", () => BackupJob.InstalledApps().Count + " logiciel(s)");
            if (!Env.IsWinPE) Test("Programmes au démarrage", () => StartupModule.ReadAll().Count + " entrée(s)");

            // Rapports (construits en mémoire, rien n'est rangé dans les fiches)
            Test("Rapport d'intervention", () =>
            {
                var html = InterventionReport.Build();
                if (!html.Contains("</html>") || !html.Contains(ReportStyle.DarkScreenCss)) throw new Exception("HTML incomplet");
                return (html.Length / 1024) + " Ko";
            });

            // Chaque écran se construit sans erreur (sans être affiché, donc sans lancer d'analyse)
            foreach (var t in typeof(ModuleView).Assembly.GetTypes()
                         .Where(t => typeof(ModuleView).IsAssignableFrom(t) && !t.IsAbstract && t != typeof(ModuleView) && t.GetConstructor(Type.EmptyTypes) != null)
                         .OrderBy(t => t.Name))
            {
                var type = t;
                Test("Écran " + type.Name, () =>
                {
                    using (var v = (ModuleView)Activator.CreateInstance(type))
                    {
                        if (Env.IsWinPE && !v.WorksInWinPE) return "pas dans WinPE";
                        v.CreateControl();
                        return v.Title;
                    }
                }, ui: true);
            }
            Test("Recherche : chaque action mène à un écran et une carte qui existent", () =>
            {
                using (var f = new MainForm())
                {
                    var missing = new List<string>();
                    foreach (var a in ActionIndex.All.Where(x => (x.WinPE ?? Env.IsWinPE) == Env.IsWinPE))
                    {
                        if (!f.Titles.Contains(a.Module)) { if (!Env.IsWinPE && a.Module != "Outils WinPE" && a.Module != "Clé WinPE") missing.Add(a.Label + " → " + a.Module); continue; }
                        if (a.Card == null) continue;
                        using (var v = f.CreateModule(a.Module))
                            if (ModuleView.FindCard(v, a.Card) == null) missing.Add(a.Label + " → " + a.Module + " > " + a.Card);
                    }
                    if (missing.Count > 0) throw new Exception(string.Join(" ; ", missing));
                    return ActionIndex.All.Count + " action(s)";
                }
            }, 120, ui: true);
            if (!Env.IsWinPE) Test("Ouverture sans droits administrateur (via le Bureau)", () =>
            {
                var flag = Path.Combine(Env.DataDir("Config"), "essai-bureau.txt");
                try { File.Delete(flag); } catch { }
                var viaDesktop = Shell.OpenAsUser(Runner.Sys("cmd.exe"), "/c echo ok>\"" + flag + "\"");
                for (int i = 0; i < 40 && !File.Exists(flag); i++) System.Threading.Thread.Sleep(250);
                var ok = File.Exists(flag);
                try { File.Delete(flag); } catch { }
                if (!ok) throw new Exception("rien n'a été lancé (via le Bureau : " + viaDesktop + ")");
                return viaDesktop ? "par l'Explorateur" : "directement (pas de Bureau sur cette machine)";
            });
            Test("Polices", () =>
            {
                var bad = new[] { "Segoe UI", "Segoe UI Semibold", "Consolas" }.Where(f => !UiFonts.IsUpright(f)).ToList();
                var used = "textes en " + Theme.Body.Name + ", titres en " + Theme.H1.Name;
                using (var all = new System.Drawing.Text.InstalledFontCollection())
                    return bad.Count == 0 ? used : used + " · absentes ou en italique : " + string.Join(", ", bad) + " · installées : " + string.Join(", ", all.Families.Select(f => f.Name));
            }, ui: true);
            Test("Boîte de message sombre", () =>
            {
                var t = typeof(DarkMessageBox).GetNestedTypes(BindingFlags.NonPublic).First(x => typeof(Form).IsAssignableFrom(x));
                using (var f = (Form)Activator.CreateInstance(t, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null,
                           new object[] { "Texte d'essai\nsur deux lignes", "Rsolve", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2 }, null))
                {
                    f.CreateControl();
                    return f.Controls.Count + " zone(s), " + f.Width + "×" + f.Height;
                }
            }, ui: true);

            // Internet : informatif seulement (le réseau de la machine de test peut manquer)
            if (!Env.IsWinPE) Test("Analyse des pilotes (Windows Update + Catalogue)", () =>
            {
                var r = new Engine().Analyse((a, b) => { }, s => { });
                var risky = r.Updates.Count(u => u.IsSensitive);
                return r.Updates.Count + " proposée(s), " + r.Updates.Count(u => u.IsSelected) + " cochée(s), " + risky + " à risque non cochée(s)"
                       + (r.WuError != null ? " · Windows Update : " + r.WuError : "")
                       + (r.Updates.Any(u => u.IsSensitive && u.IsSelected) ? " · ERREUR : pilote à risque coché" : "");
            }, 420, network: true);

            Line("");
            Line(_ok + " réussi(s), " + _warned + " avertissement(s), " + _failed + " échec(s).");
            try { Perf.HardwareMonitor.Shutdown(); } catch { }
            try { File.WriteAllText(outFile, Out.ToString(), new UTF8Encoding(true)); } catch { }
            return _failed;
        }

        /// <summary>Essais sur disques virtuels (voir SelfTestDisks) : « --autotest-disques resultat.txt ».</summary>
        public static int RunDisks(string outFile)
        {
            Line("Rsolve Boîte à outils : essais sur disques virtuels du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"));
            Line("");
            try { SelfTestDisks.RunAsync((name, f) => Test(name, () => f().GetAwaiter().GetResult(), 600)).GetAwaiter().GetResult(); }
            catch (Exception ex) { _failed++; Line("ÉCHEC " + ex); }
            Line("");
            Line(_ok + " réussi(s), " + _failed + " échec(s) sur disques virtuels.");
            try { File.WriteAllText(outFile, Out.ToString(), new UTF8Encoding(true)); } catch { }
            return _failed;
        }

        static string Describe(object result)
        {
            if (result == null) return "rien à signaler";
            if (result is Check c) return Check.LabelOf(c.Level) + " · " + c.Text;
            if (result is IEnumerable<Check> list)
            {
                var l = list.ToList();
                return l.Count == 0 ? "rien à signaler" : string.Join(" | ", l.Select(x => Check.LabelOf(x.Level) + " · " + x.Text));
            }
            return result.ToString();
        }

        /// <summary>Un test : réussi, en échec (exception ou délai dépassé), ou avertissement s'il dépend d'internet.</summary>
        /// <param name="ui">écran ou fenêtre : construit sur le fil principal (STA), comme dans l'appli.</param>
        static void Test(string name, Func<object> f, int seconds = 45, bool network = false, bool ui = false)
        {
            var sw = Stopwatch.StartNew();
            string detail;
            bool ok;
            try
            {
                if (ui) { detail = Convert.ToString(f()); ok = true; }
                else
                {
                    var task = Task.Run(f);
                    if (!task.Wait(TimeSpan.FromSeconds(seconds))) { ok = false; detail = "délai dépassé (" + seconds + " s)"; }
                    else { ok = true; detail = Convert.ToString(task.Result); }
                }
            }
            catch (Exception ex)
            {
                var e = ex is AggregateException a ? a.Flatten().InnerException : ex;
                if (e is TargetInvocationException t && t.InnerException != null) e = t.InnerException;
                ok = false;
                detail = e.GetType().Name + " : " + e.Message + Environment.NewLine + "      " + (e.StackTrace ?? "").Trim().Split('\n').FirstOrDefault()?.Trim();
            }
            if (ok && detail.IndexOf("ERREUR", StringComparison.Ordinal) >= 0) ok = false;
            var tag = ok ? "OK    " : network ? "AVERT " : "ÉCHEC ";
            if (ok) _ok++; else if (network) _warned++; else _failed++;
            Line(tag + name + " (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s) : " + Shorten(detail));
        }

        static string Shorten(string s)
        {
            s = (s ?? "").Replace("\r", "");
            return s.Length > 400 ? s.Substring(0, 400) + "…" : s;
        }

        static void Line(string s) => Out.AppendLine(s);
    }
}
