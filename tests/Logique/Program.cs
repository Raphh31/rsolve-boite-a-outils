using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rsolve.Core;
using RsolvePilotes.Services;
using Rsolve.Disks;
using Rsolve.Perf;
using Check2 = Rsolve.Core.Check;

namespace Rsolve.Tests
{
    /// <summary>Petit lanceur de tests sans dépendance (pas d'accès à NuGet partout).</summary>
    static class Program
    {
        static int _ok, _ko;

        static void Check(bool condition, string name)
        {
            if (condition) { _ok++; return; }
            _ko++;
            Console.WriteLine("ÉCHEC : " + name);
        }

        static void Near(double actual, double expected, double tolerance, string name)
            => Check(Math.Abs(actual - expected) <= tolerance, name + " (attendu " + expected + ", obtenu " + actual + ")");

        static int Main()
        {
            Run("Formats", Formats);
            Run("Benchmark : calculs", BenchMath);
            Run("Benchmark : lecture des CSV PresentMon", BenchCsv);
            Run("Benchmark : avis en clair", BenchVerdicts);
            Run("Overlay RTSS", Overlay);
            Run("Firmwares SSD", Firmware);
            Run("Santé des disques", Health);
            Run("Test de vitesse : avis", Speed);
            Run("Test de surface : conclusion", Surface);
            Run("Disque derrière un dock USB", Dock);
            Run("Règles de sécurité", Safety);
            Run("Fiches clients", Clients);
            Run("Bilans : comparaison avant / après", Compare);
            Run("Périphériques disparus", Devices);
            Run("Journaux : avancement et résultat de SFC", Logs);
            Run("Recherche d'une action", Search);
            Run("Séance : enregistrer et reprendre", SessionRoundTrip);
            Run("Ce qui prend de la place", Space);
            Run("Plantages : une ligne par écran bleu", Crashes);
            Run("Disques : évolution entre deux passages", Trend);
            Run("Clonage : table de partitions GPT", CloneGpt);
            Run("Clonage : disque plus petit ou plus grand", ClonePlans);
            Run("Clonage : disque MBR", CloneMbr);
            Run("Clonage : zones utilisées", CloneExtents);
            Console.WriteLine(_ok + " vérification(s) réussie(s), " + _ko + " échec(s).");
            return _ko == 0 ? 0 : 1;
        }

        static void Run(string name, Action test)
        {
            try { test(); }
            catch (Exception ex) { _ko++; Console.WriteLine("ÉCHEC : " + name + " a planté : " + ex); }
        }

        // ------------------------------------------------------------------

        static void Logs()
        {
            Check(LogRules.ProgressKey("La vérification 12% est terminée.") == LogRules.ProgressKey("La vérification 100% est terminée."), "SFC : même barre");
            Check(LogRules.ProgressKey("[====      12.0%      ]") == LogRules.ProgressKey("[=========== 58.3% ===]"), "DISM : même barre");
            Check(LogRules.ProgressKey("Opération réussie.") == null, "ligne normale");
            Check(LogRules.ProgressKey("") == null, "ligne vide");
            Check(LogRules.ProgressKey("Copie 12 %") != LogRules.ProgressKey("Vérification 12 %"), "deux opérations différentes");
            Check(LogRules.ReadSfc("Le programme de protection des ressources Windows n’a trouvé aucune violation d’intégrité.") == LogRules.SfcResult.Clean, "SFC propre (fr)");
            Check(LogRules.ReadSfc("La protection des ressources Windows a trouvé des fichiers endommagés et les a réparés.") == LogRules.SfcResult.Repaired, "SFC réparé (fr)");
            Check(LogRules.ReadSfc("Windows Resource Protection found corrupt files but was unable to fix some of them.") == LogRules.SfcResult.NotAllRepaired, "SFC incomplet (en)");
            Check(LogRules.ReadSfc("Windows Resource Protection found corrupt files and successfully repaired them.") == LogRules.SfcResult.Repaired, "SFC réparé (en)");
            Check(LogRules.ReadSfc("Windows Resource Protection could not perform the requested operation.") == LogRules.SfcResult.CouldNotRun, "SFC impossible (en)");
            Check(LogRules.ReadSfc("bla") == LogRules.SfcResult.Unknown, "SFC inconnu");
        }

        static void Space()
        {
            var root = Path.Combine(Path.GetTempPath(), "rsolve-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "a", "b"));
                File.WriteAllBytes(Path.Combine(root, "petit.txt"), new byte[1000]);
                File.WriteAllBytes(Path.Combine(root, "a", "moyen.bin"), new byte[5000]);
                using (var f = File.Create(Path.Combine(root, "a", "b", "gros.bin"))) f.SetLength(SpaceScanner.BigFile + 10);
                var n = SpaceScanner.Scan(root, null, System.Threading.CancellationToken.None);
                Check(n.Size == SpaceScanner.BigFile + 10 + 6000, "total de l'arborescence : " + n.Size);
                Check(n.Files == 3, "nombre de fichiers");
                Check(n.Folders.Count == 1 && n.Folders[0].Size == SpaceScanner.BigFile + 10 + 5000, "taille du sous-dossier");
                Check(n.SmallFiles == 1000, "petits fichiers de la racine");
                var big = SpaceScanner.Biggest(n, 5);
                Check(big.Count == 1 && big[0].Key == Path.Combine(root, "a", "b", "gros.bin"), "plus gros fichier");
                Check(SpaceScanner.Explain("PAGEFILE.SYS").Length > 0 && SpaceScanner.Explain("photos").Length == 0, "explications");
            }
            finally { try { Directory.Delete(root, true); } catch { } }
        }

        static void Trend()
        {
            // Usure : un SSD à 84 % de vie restante va bien, à 25 % on prévient, à 8 % on remplace
            foreach (var (life, level) in new[] { (84, HealthLevel.Good), (45, HealthLevel.Good), (25, HealthLevel.Caution), (8, HealthLevel.Bad) })
            {
                var ssd = new DiskInfo { IsSsd = true, LifeLeft = life };
                HealthEvaluator.Evaluate(ssd);
                Check(ssd.Level == level && ssd.Health == life, "SSD à " + life + " % : " + ssd.Level + ", " + ssd.Health);
            }
            var old = new DiskRecord { When = new DateTime(2026, 3, 1), Serial = "WD-1234", Model = "WDC", Health = 90, Reallocated = 8, Pending = 0, Written = 1000 };
            var now = new DiskRecord { When = new DateTime(2026, 12, 1), Serial = "wd-1234", Model = "WDC", Health = 80, Reallocated = 16, Pending = 0, Written = 5_000_001_000 };
            var c = DiskRecord.Compare(old, now);
            Check(c.HasValue && c.Value.worse && c.Value.text.Contains("+8 secteur") && c.Value.text.Contains("5 Go"), "dégradation : " + c?.text);
            now.Reallocated = 8;
            c = DiskRecord.Compare(old, now);
            Check(c.HasValue && !c.Value.worse, "valeur élevée mais stable : pas d'alerte");
            Check(DiskRecord.Compare(old, new DiskRecord { When = now.When, Serial = "AUTRE" }) == null, "autre disque : rien à comparer");
            var r = DiskRecord.Parse(now.Line());
            Check(r.When == now.When && r.Serial == now.Serial && r.Written == now.Written && r.LifeLeft == null && r.Reallocated == 8, "relevé enregistré et relu");
            Check(DiskRecord.Parse("abîmé") == null, "ligne abîmée");
            old.LifeLeft = 60; now.LifeLeft = 20;
            c = DiskRecord.Compare(old, now);
            Check(c.Value.worse && c.Value.text.Contains("fin de vie"), "usure rapide signalée");
        }

        static void Crashes()
        {
            var t = new DateTime(2026, 12, 1, 10, 0, 0);
            var list = new List<(DateTime, bool, long)>
            {
                (t, true, 0x124), (t.AddMinutes(1), true, 0x124), (t.AddMinutes(1), false, 0),      // un écran bleu, trois traces
                (t.AddHours(5), false, 0), (t.AddHours(5).AddMinutes(2), false, 0),                 // une coupure, deux traces
                (t.AddHours(8), true, 0x1A), (t.AddHours(8).AddMinutes(5), true, 0x50),             // deux écrans bleus différents, rapprochés
            };
            var keep = CrashRules.OnePerCrash(list);
            Check(keep.Count == 4, "4 plantages et pas 7 (" + string.Join(",", keep) + ")");
            Check(keep.Count(i => list[i].Item2) == 3, "3 écrans bleus");
            var head = new byte[0x40];
            System.Text.Encoding.ASCII.GetBytes("PAGEDUMP").CopyTo(head, 0);
            head[0x20] = 0x4C; head[0x21] = 0x01; head[0x28] = 0xD1;
            Check(CrashRules.DumpCode(head) == 0xD1, "minidump 32 bits");
            System.Text.Encoding.ASCII.GetBytes("PAGEDU64").CopyTo(head, 0);
            head[0x38] = 0x9F;
            Check(CrashRules.DumpCode(head) == 0x9F, "minidump 64 bits");
            Check(CrashRules.Leads(new long[] { 0x1AB }, 0).Count == 0, "0x1AB n'est pas 0x1A");
            Check(CrashRules.Leads(new long[] { 0x124 }, 0).Count == 1 && CrashRules.Leads(new long[0], 2).Count == 1, "pistes");
        }

        const long Mib = 2048;   // 1 Mio en secteurs de 512 octets

        /// <summary>Disque Windows typique : EFI, MSR, C:, récupération.</summary>
        static DiskTable WindowsDisk(long cMib, long recoveryGapMib = 0)
        {
            var t = new DiskTable { IsGpt = true, Mbr = new byte[512], DiskId = Guid.NewGuid() };
            long at = Mib;
            void Add(Guid type, long mib, long gap = 0)
            {
                at += gap * Mib;
                t.Entries.Add(new DiskTable.Entry { Slot = t.Entries.Count, Type = type, Id = Guid.NewGuid(), Start = at, End = at + mib * Mib - 1 });
                at += mib * Mib;
            }
            Add(DiskTable.EfiType, 100); Add(DiskTable.MsrType, 16); Add(DiskTable.DataType, cMib); Add(DiskTable.RecoveryType, 700, recoveryGapMib);
            return t;
        }

        static byte[] Disk(DiskTable t, long sectors)
        {
            var d = new byte[sectors * 512];
            foreach (var (lba, data) in t.Build(sectors)) Array.Copy(data, 0, d, lba * 512, data.Length);
            return d;
        }

        static Func<long, int, byte[]> Reader(byte[] d) => (lba, n) => { var b = new byte[n * 512]; Array.Copy(d, lba * 512, b, 0, b.Length); return b; };

        static void CloneGpt()
        {
            Check(DiskTable.Crc32(System.Text.Encoding.ASCII.GetBytes("123456789"), 0, 9) == 0xCBF43926, "CRC32 de référence");
            var t = WindowsDisk(20);
            long sectors = 1000 * Mib;
            var d = Disk(t, sectors);
            var r = DiskTable.Read(Reader(d), 512, sectors);
            Check(r.IsGpt && r.Entries.Count == 4 && r.DiskId == t.DiskId, "relecture de la table");
            Check(r.Entries[2].Id == t.Entries[2].Id && r.Entries[2].Start == t.Entries[2].Start && r.Entries[2].End == t.Entries[2].End, "partition identique");
            // Table principale abîmée : la copie de secours sert
            d[512 + 60] ^= 0xFF;
            Check(DiskTable.Read(Reader(d), 512, sectors).Entries.Count == 4, "copie de secours");
            d[(sectors - 1) * 512 + 60] ^= 0xFF;
            bool refused = false;
            try { DiskTable.Read(Reader(d), 512, sectors); } catch (InvalidOperationException) { refused = true; }
            Check(refused, "deux tables abîmées : refusé");
            refused = false;
            try { DiskTable.Read(Reader(new byte[1024 * 512]), 512, 1024); } catch (InvalidOperationException) { refused = true; }
            Check(refused, "disque vierge : refusé");
        }

        static void NoOverlap(ClonePlan p, long last, string name)
        {
            long end = 0;
            foreach (var m in p.Moves.OrderBy(x => x.To.Start))
            {
                Check(m.To.Start > end, name + " : pas de chevauchement");
                Check(m.To.Start % Mib == 0, name + " : aligné sur 1 Mio");
                Check(m.To.Sectors >= m.From.Sectors, name + " : aucune partition rétrécie");
                end = m.To.End;
            }
            Check(end <= last, name + " : tient sur le disque");
        }

        static void ClonePlans()
        {
            // Même taille : rien ne bouge
            var t = WindowsDisk(20000);
            long size = 20817 * Mib + 40;
            var p = ClonePlan.Make(t, size, 2, true);
            Check(p.Problem == null && p.Moves.All(m => !m.Shifted && !m.Grows), "même taille : identique");

            // Disque plus grand : C: grandit, la récupération va au bout
            long big = 60000 * Mib;
            p = ClonePlan.Make(t, big, 2, true);
            NoOverlap(p, t.LastUsable(big), "plus grand");
            Check(p.Moves[2].Grows && !p.Moves[2].Shifted, "C: agrandi sur place");
            Check(p.Moves[3].Shifted && !p.Moves[3].Grows, "récupération déplacée sans changer de taille");
            Check(t.LastUsable(big) - p.Moves[3].To.End < 2 * Mib, "tout l'espace est utilisé");
            p = ClonePlan.Make(t, big, 2, false);
            Check(p.Moves.All(m => !m.Shifted && !m.Grows), "sans agrandir : identique");

            // Disque plus petit, C: déjà réduit (trou avant la récupération) : on resserre
            t = WindowsDisk(20000, 30000);
            long small = 25000 * Mib;
            p = ClonePlan.Make(t, small, 2, true);
            Check(p.Problem == null, "plus petit : possible");
            NoOverlap(p, t.LastUsable(small), "plus petit");
            Check(p.Moves[2].Grows, "C: reprend la place qui reste");

            // Trop petit : combien il manque
            p = ClonePlan.Make(t, 15000 * Mib, 2, true);
            Check(p.Problem != null && p.MissingBytes > 5000L * 1024 * 1024 && p.MissingBytes < 7000L * 1024 * 1024, "trop petit : " + p.MissingBytes / 1048576 + " Mio manquants");

            // Nouveaux identifiants (disque de données) ou les mêmes (disque Windows)
            p = ClonePlan.Make(t, small, 2, false);
            var same = p.Result(t, false, Guid.NewGuid);
            Check(same.DiskId == t.DiskId && same.Entries[2].Id == t.Entries[2].Id, "identifiants gardés");
            var other = p.Result(t, true, Guid.NewGuid);
            Check(other.DiskId != t.DiskId && other.Entries[2].Id != t.Entries[2].Id && other.Entries[2].Type == t.Entries[2].Type, "nouveaux identifiants");
            // La table écrite sur le petit disque se relit
            var r = DiskTable.Read(Reader(Disk(other, 60 * Mib)), 512, 60 * Mib);
            Check(r.Entries.Count == 4 && r.DiskId == other.DiskId, "table du nouveau disque relue");
        }

        static void CloneMbr()
        {
            var t = new DiskTable { Mbr = new byte[512] };
            t.Mbr[510] = 0x55; t.Mbr[511] = 0xAA; t.Mbr[0] = 0x33; t.Mbr[440] = 0x12;
            t.Entries.Add(new DiskTable.Entry { Slot = 0, MbrType = 7, Active = true, Start = Mib, End = 101 * Mib - 1 });
            t.Entries.Add(new DiskTable.Entry { Slot = 1, MbrType = 7, Start = 101 * Mib, End = 1000 * Mib - 1 });
            var r = DiskTable.Read(Reader(Disk(t, 1100 * Mib)), 512, 1100 * Mib);
            Check(!r.IsGpt && r.Entries.Count == 2 && r.Entries[0].Active && !r.Entries[1].Active, "table MBR relue");
            Check(r.Mbr[0] == 0x33 && r.Mbr[440] == 0x12, "programme de démarrage et signature gardés");
            var p = ClonePlan.Make(t, 3000 * Mib, 1, true);
            Check(p.Moves[1].Grows && !p.Moves[1].Shifted, "dernière partition agrandie");
            p = ClonePlan.Make(t, 3000 * Mib, 0, true);
            Check(!p.Grows, "MBR : une partition du milieu n'est pas agrandie");
            p = ClonePlan.Make(t, 500 * Mib, 1, true);
            Check(p.Problem != null, "MBR : disque trop petit refusé (rien n'est déplacé)");
            // Au-delà de 2 To, un disque MBR ne sait plus compter
            p = ClonePlan.Make(t, 6_000_000_000L, 1, true);
            Check(p.Moves[1].To.End < 0xFFFFFFFFL, "MBR : limité à 2 To");
        }

        static void CloneExtents()
        {
            const int C = 4096;
            // 32 clusters : 0-7 occupés, 8-15 libres, 16 occupé, 17-31 libres
            var e = UsedMap.Extents(new byte[] { 0xFF, 0, 0x01, 0 }, 32, C, 33 * C, 0);
            Check(e.Count == 3 && e[0] == (0, 8 * C) && e[1] == (16 * C, C) && e[2] == (32 * C, C), "zones exactes, fin comprise");
            e = UsedMap.Extents(new byte[] { 0xFF, 0, 0x01, 0 }, 32, C, 32 * C, 1 << 20);
            Check(e.Count == 1 && e[0] == (0, 17 * C), "petits trous réunis");
            e = UsedMap.Extents(new byte[] { 0, 0 }, 10, C, 10 * C, 0);
            Check(e.Count == 0, "partition vide");
            // Comparaison avec un calcul naïf sur des cartes au hasard
            var rnd = new Random(42);
            for (int n = 0; n < 200; n++)
            {
                int clusters = rnd.Next(1, 400);
                var bits = new byte[(clusters + 7) / 8];
                for (int i = 0; i < clusters; i++) if (rnd.Next(3) == 0) bits[i >> 3] |= (byte)(1 << (i & 7));
                var covered = new bool[clusters];
                foreach (var (o, l) in UsedMap.Extents(bits, clusters, C, (long)clusters * C, rnd.Next(4) * C))
                    for (long k = o / C; k < (o + l) / C; k++) covered[k] = true;
                for (int i = 0; i < clusters; i++)
                    if ((bits[i >> 3] >> (i & 7) & 1) != 0 && !covered[i]) { Check(false, "cluster occupé oublié (essai " + n + ")"); return; }
            }
            Check(true, "aucun cluster occupé oublié");
            var boot = new byte[512];
            System.Text.Encoding.ASCII.GetBytes("NTFS    ").CopyTo(boot, 3);
            BitConverter.GetBytes((ushort)512).CopyTo(boot, 0x0B); boot[0x0D] = 8; BitConverter.GetBytes(204799L).CopyTo(boot, 0x28);
            Check(UsedMap.Ntfs(boot) == (4096, 25599), "NTFS : taille et nombre de clusters");
            boot[0x0D] = 0xF4;   // 2^12 secteurs : clusters de 2 Mo
            Check(UsedMap.Ntfs(boot)?.clusterSize == 2 * 1024 * 1024, "NTFS : gros clusters");
            System.Text.Encoding.ASCII.GetBytes("-FVE-FS-").CopyTo(boot, 3);
            Check(UsedMap.Ntfs(boot) == null, "BitLocker : copie complète");
        }

        static void Search()
        {
            string First(string q) => ActionIndex.Find(q).FirstOrDefault()?.Label ?? "";
            Check(First("ecran bleu") == "Écrans bleus et plantages", "« ecran bleu » : " + First("ecran bleu"));
            Check(First("imprimante") == "Imprimante bloquée", "« imprimante »");
            Check(First("cloner") == "Cloner un disque", "« cloner »");
            Check(ActionIndex.Find("wifi").Count >= 3, "« wifi » trouve plusieurs outils");
            Check(ActionIndex.Find("wi-fi").Count >= 3, "« wi-fi » aussi");
            Check(First("bsod") == "Écrans bleus et plantages", "« bsod »");
            Check(!SafetyRules.HasWord("Industrial Tools", new[] { "trial" }) && SafetyRules.HasWord("Office Trial", new[] { "trial" }), "mot entier seulement");
            Check(SafetyRules.HasWord("Booking.com", new[] { "booking.com" }) && SafetyRules.HasWord("AVG Antivirus", new[] { "avg" }), "mots avec point ou majuscules");
            Check(SafetyRules.IsOddStartupFolder(@"C:\Users\a\AppData\Roaming\x.exe") && !SafetyRules.IsOddStartupFolder(@"C:\Users\a\AppData\Local\Discord\Update.exe"), "dossier inhabituel au démarrage");
            Check(SafetyRules.IsScript(@"C:\a\B.VBS") && !SafetyRules.IsScript(@"C:\a\b.exe"), "script au démarrage");
            Check(First("son") == "Plus de son", "« son » : " + First("son"));
            Check(ActionIndex.Find("xyzxyz").Count == 0, "rien trouvé");
            Check(ActionIndex.Find("  ").Count == 0, "recherche vide");
        }

        static void SessionRoundTrip()
        {
            var d = new SessionData
            {
                Started = new DateTime(2026, 12, 21, 14, 5, 0), Saved = new DateTime(2026, 12, 21, 15, 0, 30), Client = "Mme Dupont\tTest",
                Notes = "Ligne 1\nC:\\nouveau \\ fin\n", PcLine = "PC · 16 Go", CheckTime = new DateTime(2026, 12, 21, 14, 10, 0),
                First = new List<Check2> { Check2.Of("Disque", HealthLevel.Bad, "Mauvais", "Remplacer") },
                Last = new List<Check2> { Check2.Of("Disque", HealthLevel.Good, "Neuf") },
                Report = "Rapport.html", ReportLine = "2026-12-21 14:30\tMme Dupont\tRésumé\tRapport.html",
            };
            d.Log.Add(new SessionData.LogLine { Time = new DateTime(2026, 12, 21, 14, 20, 0), Level = HealthLevel.Good, Area = "Nettoyage", Text = "2 Go libérés" });
            var r = SessionData.Read(d.Write());
            Check(r != null && r.Client == d.Client && r.Notes == d.Notes, "client et notes identiques");
            Check(r.Started == d.Started && r.Saved == d.Saved && r.CheckTime == d.CheckTime, "dates identiques");
            Check(r.First.Count == 1 && r.First[0].Level == HealthLevel.Bad && r.First[0].Advice == "Remplacer", "premier bilan");
            Check(r.Last.Count == 1 && r.Last[0].Level == HealthLevel.Good, "dernier bilan");
            Check(r.Log.Count == 1 && r.Log[0].Text == "2 Go libérés" && r.ReportLine == d.ReportLine, "journal et rapport");
            Check(SessionData.Read("n'importe quoi") == null, "fichier étranger refusé");
            Check(SessionData.Read("version\t1\nfait\tpas une date\tGood\ta\tb") is SessionData bad && bad.Log.Count == 0, "ligne abîmée ignorée");
            Check(Check2.FixFor(Check2.Of("Espace C:", HealthLevel.Bad, ""), false)?.module == "Nettoyage", "constat vers écran");
            Check(Check2.FixFor(Check2.Of("Espace C:", HealthLevel.Good, ""), false) == null, "rien à régler quand tout va bien");
            Check(Check2.ClientAdvice(Check2.Of("x", HealthLevel.Bad, "", "Module Nettoyage.")) == "", "conseil technique pas montré au client");
        }

        static void Formats()
        {
            Check(Fmt.Size(1_000_000_000) == "1 Go", "1 Go décimal");
            Check(Fmt.Size(1536) == "1,5 Ko", "1,5 Ko");
            Check(Fmt.Size(0) == "0", "zéro");
            Check(Fmt.Size(1L << 30, false) == "1 Go", "1 Gio binaire");
            Check(Fmt.Hours(30) == "30 h", "heures courtes");
        }

        static List<double> Frames(params (int count, double ms)[] parts)
        {
            var l = new List<double>();
            foreach (var (count, ms) in parts) for (int i = 0; i < count; i++) l.Add(ms);
            return l;
        }

        static void BenchMath()
        {
            var r = new BenchResult();
            BenchAnalyzer.Compute(r, Frames((1000, 10)));
            Near(r.AvgFps, 100, 1e-9, "FPS moyen constant");
            Near(r.Low1, 100, 1e-9, "1 % low constant");
            Check(r.Stutters == 0, "aucune saccade");
            Check(r.FpsPerSecond.Count == 10, "10 secondes de FPS");
            Near(r.DurationSec, 10, 1e-9, "durée");

            r = new BenchResult();
            BenchAnalyzer.Compute(r, Frames((990, 10), (10, 50)));
            Near(r.AvgFps, 1000 / 10.4, 1e-6, "FPS moyen = images / temps");
            Near(r.Low1Avg, 20, 1e-9, "moyenne du pire 1 %");
            Check(r.Stutters == 10, "10 saccades détectées");
            Near(r.StutterPercentTime, 0.5 / 10.4 * 100, 1e-6, "part du temps en saccades");
            Near(r.MaxFrameMs, 50, 1e-9, "image la plus lente");
            Check(r.Low01 <= r.Low1, "0,1 % low ≤ 1 % low");

            r = new BenchResult();
            BenchAnalyzer.Compute(r, new List<double> { 16.6 });
            Check(r.Error != null, "trop peu d'images signalé");
        }

        static string WriteTemp(string content)
        {
            var f = Path.Combine(Path.GetTempPath(), "rsolve-test-" + Guid.NewGuid().ToString("N") + ".csv");
            File.WriteAllText(f, content);
            return f;
        }

        static void BenchCsv()
        {
            // Format 1.x / 2.x par défaut, deux chaînes d'affichage : on garde la principale
            var csv = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInSeconds,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange\n";
            for (int i = 0; i < 300; i++) csv += "game.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip," + (i * 0.01) + ",NA,10.0,10.0\n";
            for (int i = 0; i < 20; i++) csv += "game.exe,1234,0x2,DXGI,0,0,1,Composed: Flip," + (i * 0.1) + ",NA,100.0,100.0\n";
            csv += "game.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip,9,NA,NA,NA\n";
            var f = WriteTemp(csv);
            try
            {
                var r = BenchAnalyzer.Analyze(f);
                Check(r.Error == null, "CSV 1.x lu sans erreur");
                Check(r.Frames == 300, "chaîne principale choisie (300 images)");
                Near(r.AvgFps, 100, 1e-6, "FPS moyen depuis le CSV");
                Check(r.Api == "DXGI", "API lue");
                Check(r.PresentMode.StartsWith("Hardware"), "mode d'affichage lu");
            }
            finally { File.Delete(f); }

            // Métriques 2.x : colonne FrameTime
            csv = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,CPUStartTime,FrameTime,CPUBusy\n";
            for (int i = 0; i < 100; i++) csv += "game.exe,1,0xA,Vulkan,0,0," + i + ",5.0,1.0\n";
            f = WriteTemp(csv);
            try
            {
                var r = BenchAnalyzer.Analyze(f);
                Check(r.Error == null && Math.Abs(r.AvgFps - 200) < 1e-6, "CSV 2.x (FrameTime)");
            }
            finally { File.Delete(f); }

            Check(BenchAnalyzer.Analyze(Path.Combine(Path.GetTempPath(), "inexistant-rsolve.csv")).Error != null, "fichier absent signalé");
        }

        static void BenchVerdicts()
        {
            var r = new BenchResult();
            BenchAnalyzer.Compute(r, Frames((600, 1000.0 / 60)));
            var v = BenchReport.Verdicts(r);
            Check(v.Any(x => x.level == "info" && x.text.Contains("60")), "plafond à 60 FPS repéré");

            r = new BenchResult();
            BenchAnalyzer.Compute(r, Frames((1000, 7)));   // 142,9 FPS stables, proches de 144 mais GPU à fond : pas un plafond
            r.Sensors = Enumerable.Range(0, 10).Select(i => new KeyMetrics { GpuLoad = 99, GpuTemp = 70 }).ToList();
            v = BenchReport.Verdicts(r);
            Check(v.Any(x => x.level == "good" && x.text.Contains("à fond")), "carte graphique à fond");

            r = new BenchResult();
            BenchAnalyzer.Compute(r, Frames((500, 8), (500, 9)));
            r.Sensors = Enumerable.Range(0, 10).Select(i => new KeyMetrics { GpuLoad = 60 }).ToList();
            v = BenchReport.Verdicts(r);
            Check(v.Any(x => x.level == "caution" && x.text.Contains("60 %")), "carte graphique sous-utilisée");
        }

        static void Overlay()
        {
            var k = new KeyMetrics { GpuTemp = 64.4f, GpuLoad = 98, GpuClock = 2430, GpuPower = 245, VramUsedMb = 9216, CpuTemp = 71, CpuLoad = 38, RamUsedGb = 10.25f };
            var o = new OverlayOptions();
            var tagged = OverlayText.Build(k, o, true);
            Check(tagged.StartsWith("<C0=14B8A6>"), "variables de couleur en tête");
            Check(tagged.Contains("<FR>"), "FPS fourni par RTSS");
            Check(tagged.Contains(">64<"), "température arrondie");
            Check(tagged.Contains("9.0"), "mémoire vidéo en Go");
            Check(tagged.Length < 4096, "tient dans l'emplacement RTSS");

            var plain = OverlayText.Build(k, o, false);
            Check(!plain.Contains("<"), "sans balises pour les vieux RTSS");
            Check(plain.Contains("GPU") && plain.Contains("CPU"), "lignes GPU et CPU");

            var empty = OverlayText.Build(new KeyMetrics(), new OverlayOptions { Fps = false, FrameTime = false, Vram = false, Ram = false }, true);
            Check(!empty.Contains("GPU") && !empty.Contains("CPU"), "pas de ligne vide sans capteurs");

            var rec = OverlayText.Build(k, o, true, "00:42");
            Check(rec.Contains("REC") && rec.Contains("00:42"), "indicateur d'enregistrement");
        }

        static DiskInfo Disk(string model, string fw) => new DiskInfo { Model = model, Firmware = fw, Level = HealthLevel.Good, IsSsd = true };

        static void Firmware()
        {
            (string model, string fw, bool alert)[] cases =
            {
                ("Samsung SSD 980 PRO 2TB", "3B2QGXA7", true),
                ("Samsung SSD 980 PRO 2TB", "5B2QGXA7", false),
                ("Samsung SSD 980 PRO 1TB", "4B2QGXA7", false),
                ("Samsung SSD 990 PRO 2TB", "0B2QJXD7", true),
                ("Samsung SSD 990 PRO 2TB", "4B2QJXD7", false),
                ("WD_BLACK SN770 1TB", "731030WD", true),
                ("WD_BLACK SN770 1TB", "731130WD", false),
                ("WDS500G3X0E-00B3N0", "731100WD", true),
                ("WDS200T3B0E-00B3V0", "281040WD", true),
                ("WD Blue SN580 1TB", "281050WD", false),
                ("WD Blue SN5000 2TB", "291010WD", true),
                ("M4-CT128M4SSD2", "0009", true),
                ("M4-CT128M4SSD2", "0309", false),
                ("Samsung SSD 840 EVO 250GB", "EXT0BB6Q", true),
                ("Samsung SSD 840 EVO 250GB", "EXT0DB6Q", false),
                ("Samsung SSD 870 EVO 1TB", "SVT02B6Q", false),
                ("Crucial MX500", "", false),
            };
            foreach (var c in cases)
            {
                var d = Disk(c.model, c.fw);
                FirmwareAdvisor.Apply(d);
                Check((d.FirmwareWarning.Length > 0) == c.alert, "firmware " + c.model + " " + c.fw);
            }
            var critical = Disk("Samsung SSD 980 PRO 2TB", "3B2QGXA7");
            critical.Advice.Add("Rien à signaler. Garde quand même une sauvegarde de tes données importantes.");
            FirmwareAdvisor.Apply(critical);
            Check(critical.Level == HealthLevel.Caution, "défaut critique : état passé en Prudence");
            Check(!critical.Advice.Any(a => a.StartsWith("Rien à signaler")), "« rien à signaler » retiré");
        }

        static void Health()
        {
            var good = new DiskInfo { Bus = "NVMe", IsSsd = true, LifeLeft = 98, TemperatureC = 40, Nvme = new NvmeHealth { AvailableSpare = 100, SpareThreshold = 10 } };
            HealthEvaluator.Evaluate(good);
            Check(good.Level == HealthLevel.Good && good.Health >= 95, "SSD NVMe sain");

            var worn = new DiskInfo { Bus = "NVMe", IsSsd = true, LifeLeft = 8, Nvme = new NvmeHealth { AvailableSpare = 100, SpareThreshold = 10 } };
            HealthEvaluator.Evaluate(worn);
            Check(worn.Level == HealthLevel.Bad && worn.Health <= 8, "SSD usé plafonné par sa durée de vie");

            var hdd = new DiskInfo { Bus = "SATA", IsHdd = true, Reallocated = 120, Pending = 4, Attributes = new List<SmartAttribute>() };
            HealthEvaluator.Evaluate(hdd);
            Check(hdd.Level != HealthLevel.Good && hdd.Problems.Count >= 2, "disque dur avec secteurs abîmés");

            var unknown = new DiskInfo();
            HealthEvaluator.Evaluate(unknown);
            Check(unknown.Level == HealthLevel.Unknown, "sans données SMART : inconnu");
        }

        static void Speed()
        {
            List<SpeedLine> L(double seq) => new List<SpeedLine> { new SpeedLine { ReadMBps = seq }, new SpeedLine(), new SpeedLine(), new SpeedLine { ReadIops = 150 } };
            Check(SpeedTest.Verdict(new DiskInfo { Bus = "NVMe", IsSsd = true }, L(800)).level == HealthLevel.Caution, "NVMe lent");
            Check(SpeedTest.Verdict(new DiskInfo { Bus = "NVMe", IsSsd = true }, L(6800)).level == HealthLevel.Good, "NVMe rapide");
            Check(SpeedTest.Verdict(new DiskInfo { Bus = "SATA", IsSsd = true }, L(250)).level == HealthLevel.Caution, "SSD SATA bridé");
            Check(SpeedTest.Verdict(new DiskInfo { Bus = "USB" }, L(35)).level == HealthLevel.Caution, "USB 2");
            Check(SpeedTest.Verdict(new DiskInfo { Bus = "SATA", IsHdd = true }, L(150)).level == HealthLevel.Good, "disque dur normal");
        }

        static void Surface()
        {
            (HealthLevel level, string text) V(int fast, int slow, int verySlow, int bad, long total, bool quick = false)
                => SurfaceRules.Verdict(new[] { 0, fast, 0, slow, verySlow, bad }, fast + slow + verySlow + bad, total, quick);
            Check(V(1000, 0, 0, 0, 1000).level == HealthLevel.Good, "test complet sans défaut : bon");
            Check(V(30, 0, 0, 0, 1000).level == HealthLevel.Unknown && V(30, 0, 0, 0, 1000).text.Contains("3 %"), "test arrêté à 3 % : jamais « bon état »");
            Check(V(1, 0, 0, 0, 1000000).text.Contains("moins de 1 %"), "test à peine commencé");
            Check(V(30, 0, 0, 1, 1000).level == HealthLevel.Bad, "zone illisible, même sur un test partiel : abîmé");
            Check(V(1000000, 200, 5, 0, 1000205).level == HealthLevel.Good, "200 blocs lents sur un million : normal");
            Check(V(3800, 200, 0, 0, 4000, true).level == HealthLevel.Caution, "200 blocs lents sur 4 000 : à surveiller");
            Check(V(4000, 0, 0, 0, 4000, true).text.Contains("échantillon"), "test rapide : le dit");
            Check(SurfaceRules.Verdict(new int[6], 0, 1000, false).level == HealthLevel.Unknown, "rien lu : pas de conclusion");
            Check(SurfaceRules.StateOf(false, 1) == 5 && SurfaceRules.StateOf(true, 10) == 1 && SurfaceRules.StateOf(true, 200) == 3 && SurfaceRules.StateOf(true, 900) == 4, "états d'un bloc");
            Check(SurfaceRules.IsGone(1167) && SurfaceRules.IsGone(21) && !SurfaceRules.IsGone(23) && !SurfaceRules.IsGone(1117) && !SurfaceRules.IsGone(0), "débranché (1167) n'est pas illisible (23, 1117)");
        }

        static void Dock()
        {
            Rsolve.Core.Check P(string area, HealthLevel l) => new Rsolve.Core.Check { Area = area, Level = l, Text = "" };
            Check(Rsolve.Core.Check.Headline(new[] { P("Disque", HealthLevel.Good), P("TPM", HealthLevel.Unknown) }) == "Tout est en ordre", "tout va bien");
            Check(Rsolve.Core.Check.Headline(new[] { P("Disque", HealthLevel.Unknown) }) != "Tout est en ordre", "santé de disque illisible : jamais « tout est en ordre »");
            Check(BitConverter.ToString(UsbDock.Cdb(0xB0, 0xD0, false)) == "A1-08-0E-D0-01-00-4F-C2-A0-B0-00-00", "SMART par la commande 12 octets");
            Check(BitConverter.ToString(UsbDock.Cdb(0xB0, 0xD0, true)) == "85-08-0E-00-D0-00-01-00-00-00-4F-00-C2-A0-B0-00", "SMART par la commande 16 octets");
            Check(BitConverter.ToString(UsbDock.Cdb(0xEC, 0, false)) == "A1-08-0E-00-01-00-00-00-A0-EC-00-00", "identité du disque");
            var smart = new byte[512]; smart[0] = 16; smart[2] = 5; smart[5] = 100;
            Check(!UsbDock.IsValidSmart(smart) && !UsbDock.IsValidSmart(new byte[512]) && !UsbDock.IsValidSmart(null), "réponse fausse ou vide refusée");
            smart[511] = (byte)(256 - 121);
            Check(UsbDock.IsValidSmart(smart), "somme de contrôle juste acceptée");
            var id = new byte[512];
            void Put(int word, int words, string t) { t = t.PadRight(words * 2); for (int i = 0; i < words * 2; i++) id[word * 2 + (i ^ 1)] = (byte)t[i]; }
            Put(27, 20, "Samsung SSD 870 EVO 1TB"); Put(10, 10, "S6PTNM0T123456"); Put(23, 4, "SVT02B6Q"); id[434] = 1;
            var real = UsbDock.ParseIdentify(id);
            Check(real.Model == "Samsung SSD 870 EVO 1TB" && real.Serial == "S6PTNM0T123456" && real.Firmware == "SVT02B6Q" && real.Rotation == 1, "vrai disque lu : " + real.Model);
            Check(UsbDock.ParseIdentify(new byte[512]) == null, "identité vide refusée");
        }

        static void Safety()
        {
            // Éditeur d'une signature
            Check(SafetyRules.SignerMatches("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", "Microsoft"), "Microsoft Corporation accepté");
            Check(SafetyRules.SignerMatches("CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, C=US", "Microsoft"), "éditeur matériel Microsoft accepté");
            Check(SafetyRules.SignerMatches("CN=Intel Corporation, O=Intel Corporation, L=Santa Clara, C=US", "Intel"), "Intel accepté");
            Check(SafetyRules.SignerMatches("CN=\"Intel(R) Something\", O=Intel Corporation", "Intel"), "Intel(R) entre guillemets accepté");
            Check(!SafetyRules.SignerMatches("CN=NotMicrosoft Ltd, O=NotMicrosoft Ltd", "Microsoft"), "NotMicrosoft refusé");
            Check(!SafetyRules.SignerMatches("CN=Acme (ex-Microsoft), O=Acme", "Microsoft"), "Microsoft au milieu du nom refusé");
            Check(!SafetyRules.SignerMatches("CN=Microsofty SARL, O=Microsofty SARL", "Microsoft"), "Microsofty refusé");
            Check(!SafetyRules.SignerMatches("", "Microsoft"), "sujet vide refusé");
            Check(!SafetyRules.SignerMatches("OU=Microsoft Corporation, CN=Pirate", "Microsoft"), "OU n'est pas O");

            // Empreinte SHA-256 publiée
            var h = new string('a', 64);
            Check(SafetyRules.ParseSha256(h + "  RsolveBoiteAOutils.exe") == h, "empreinte avec nom de fichier");
            Check(SafetyRules.ParseSha256(h.ToUpperInvariant() + "\r\n") == h, "empreinte en majuscules");
            Check(SafetyRules.ParseSha256("<html>Not found</html>") == null, "page d'erreur refusée");
            Check(SafetyRules.ParseSha256("abc123") == null, "empreinte trop courte refusée");
            Check(SafetyRules.ParseSha256(null) == null, "empreinte absente");

            // Nettoyage
            var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
            Check(!SafetyRules.IsOldEnough(now.AddHours(-2), now), "fichier temporaire récent gardé");
            Check(SafetyRules.IsOldEnough(now.AddDays(-3), now), "vieux fichier temporaire supprimé");
            Check(SafetyRules.IsOwnWorkFolder("rsolve-diskpart-0123"), "dossier de travail Rsolve protégé");
            Check(!SafetyRules.IsOwnWorkFolder("chrome_installer"), "autre dossier nettoyé");

            // Partitions : création au début de l'espace libre choisi
            Check(SafetyRules.CreateOffsetKb(1024L * 1024 * 1024) == 1024 * 1024, "décalage aligné gardé (1 Go)");
            Check(SafetyRules.CreateOffsetKb(1024L * 1024 * 1024 + 1) == 1024 * 1024 + 1024, "décalage arrondi au Mo supérieur");
            Check(SafetyRules.CreateOffsetKb(0) == 1024, "jamais avant 1 Mo");

            // Sauvegarde : données hors des dossiers habituels
            Check(SafetyRules.IsUnusualProfileFolder("Projets"), "dossier perso inhabituel repéré");
            Check(SafetyRules.IsUnusualProfileFolder("Saved Games"), "sauvegardes de jeux repérées");
            Check(SafetyRules.IsUnusualProfileFolder("source"), "dossier source (développement) repéré");
            Check(!SafetyRules.IsUnusualProfileFolder("Documents"), "Documents déjà sauvegardé");
            Check(!SafetyRules.IsUnusualProfileFolder("AppData"), "AppData ignoré");
            Check(!SafetyRules.IsUnusualProfileFolder("OneDrive - Entreprise"), "OneDrive géré à part");
            Check(!SafetyRules.IsUnusualProfileFolder(".vscode"), "réglages d'outils ignorés");
            Check(SafetyRules.IsUnusualRootFolder("Photos"), "C:\\Photos repéré");
            Check(!SafetyRules.IsUnusualRootFolder("Program Files (x86)"), "Program Files ignoré");
            Check(!SafetyRules.IsUnusualRootFolder("$Recycle.Bin"), "dossiers système $ ignorés");
            Check(SafetyRules.HoldsRedirectedFolders(new[] { @"C:\Users\a\OneDrive\Bureau", @"C:\Users\a\OneDrive\Perso" }), "Bureau redirigé dans OneDrive");
            Check(!SafetyRules.HoldsRedirectedFolders(new[] { @"C:\Users\a\OneDrive\Perso" }), "OneDrive sans dossier redirigé");
            Check(SafetyRules.QuoteFolder(@"D:\Sauvegarde\") == "\"D:\\Sauvegarde\"", "dossier : barre finale retirée");
            Check(SafetyRules.QuoteFolder(@"F:\") == "\"F:\\\\\"", "racine : barre doublée devant le guillemet");
            Check(SafetyRules.QuoteFolder("F:") == "\"F:\\\\\"", "lettre seule : traitée comme la racine");
            Check(SafetyRules.QuoteFolder(@"\\nas\partage\") == "\"\\\\nas\\partage\"", "chemin réseau");
        }
        static void Clients()
        {
            // Numéros de série de remplissage (PC montés, cartes mères vendues seules)
            Check(!ClientRules.IsUsableSerial("To be filled by O.E.M."), "série de remplissage O.E.M. refusée");
            Check(!ClientRules.IsUsableSerial("Default string"), "« Default string » refusé");
            Check(!ClientRules.IsUsableSerial("System Serial Number"), "« System Serial Number » refusé");
            Check(!ClientRules.IsUsableSerial("0000000000"), "série que des zéros refusée");
            Check(!ClientRules.IsUsableSerial("N/A"), "N/A refusé");
            Check(!ClientRules.IsUsableSerial("   "), "série vide refusée");
            Check(!ClientRules.IsUsableSerial(null), "série absente refusée");
            Check(ClientRules.IsUsableSerial("8XK2JQ2"), "vrai numéro Dell accepté");
            Check(ClientRules.IsUsableSerial("PF3ABCDE"), "vrai numéro Lenovo accepté");
            Check(ClientRules.IsUsableSerial("VMware-56 4d 1a 2b"), "numéro de machine virtuelle accepté");

            Check(!ClientRules.IsUsableUuid("00000000-0000-0000-0000-000000000000"), "UUID à zéro refusé");
            Check(!ClientRules.IsUsableUuid("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"), "UUID à F refusé");
            Check(ClientRules.IsUsableUuid("4C4C4544-0038-5810-8032-B8C04F4B3232"), "vrai UUID accepté");

            Check(ClientRules.PcId("8XK2JQ2", "", "", "PC-SALON") == "8XK2JQ2", "dossier = numéro de série du BIOS");
            Check(ClientRules.PcId("Default string", "BSN12345", "", "PC") == "CM_BSN12345", "sinon numéro de la carte mère");
            Check(ClientRules.PcId("To be filled by O.E.M.", "Default string", "4C4C4544-0038-5810-8032-B8C04F4B3232", "PC").StartsWith("UUID_"), "sinon UUID");
            Check(ClientRules.PcId("", "", "", "MINWINPC") == "PC_inconnu", "nom WinPE jamais utilisé");
            Check(ClientRules.PcId("", "", "", "BUREAU-MAMAN") == "NOM_BUREAU-MAMAN", "en dernier, le nom du PC");
            Check(ClientRules.SafeId(@"..\..\Windows") == "Windows", "pas de remontée de dossier dans le nom");
            Check(ClientRules.SafeId("AB/CD:EF*") == "AB_CD_EF", "caractères interdits remplacés");
            Check(ClientRules.SafeId(new string('A', 80)).Length == 48, "nom limité à 48 caractères");

            // Historique
            var v = new ClientRules.Visit { When = new DateTime(2026, 12, 16, 14, 30, 0), Client = "Mme Dupont\t(tab)", Summary = "2 points\nà voir", Report = "Rapport_2026-12-16_14-30-00.html" };
            var line = ClientRules.HistoryLine(v);
            var back = ClientRules.ParseHistory(line);
            Check(back != null && back.When == v.When, "date relue");
            Check(back != null && back.Client == "Mme Dupont (tab)", "tabulation retirée du nom");
            Check(back != null && back.Summary == "2 points à voir", "retour à la ligne retiré du résumé");
            Check(back != null && back.Report == v.Report, "nom du rapport relu");
            Check(ClientRules.ParseHistory("ligne abîmée") == null, "ligne abîmée ignorée");
            var many = ClientRules.ParseHistory(new[] { "2026-01-02 10:00\ta\tx\t", "pas une date\tb\ty", "2026-06-01 09:00\tc\tz" });
            Check(many.Count == 2 && many[0].Client == "c", "historique trié du plus récent au plus ancien");

            var kv = ClientRules.ParseKeyValues(new[] { "Client=M. Martin", "Modele = Latitude 5490", "sans égal" });
            Check(kv["client"] == "M. Martin" && kv["Modele"] == "Latitude 5490" && kv.Count == 2, "fiche clé=valeur relue");

            // Commandes de désinstallation du registre
            Check(ClientRules.ExeOfCommand("\"C:\\Program Files\\PawnIO\\PawnIO_setup.exe\" -uninstall") == @"C:\Program Files\PawnIO\PawnIO_setup.exe", "exe entre guillemets");
            Check(ClientRules.ExeOfCommand(@"C:\Program Files (x86)\RivaTuner Statistics Server\Uninstall.exe /S") == @"C:\Program Files (x86)\RivaTuner Statistics Server\Uninstall.exe", "exe sans guillemets");
            Check(ClientRules.ExeOfCommand("MsiExec.exe /X{1234}") == "MsiExec.exe", "msiexec reconnu");
            Check(ClientRules.ExeOfCommand("\"C:\\script.cmd\" /x") == null, "pas un exe : refusé");
            Check(ClientRules.ExeOfCommand(null) == null, "commande absente");
        }

        static void Compare()
        {
            var before = new List<Rsolve.Core.Check>
            {
                Rsolve.Core.Check.Of("Espace C:", HealthLevel.Bad, "3 Go libres (2 %)."),
                Rsolve.Core.Check.Of("Pilotes", HealthLevel.Caution, "2 périphériques sans pilote."),
                Rsolve.Core.Check.Of("Antivirus", HealthLevel.Good, "Defender actif."),
                Rsolve.Core.Check.Of("Disque", HealthLevel.Caution, "disque 1"),
                Rsolve.Core.Check.Of("Disque", HealthLevel.Caution, "disque 2"),
                Rsolve.Core.Check.Of("Batterie", HealthLevel.Bad, "50 %."),
            };
            var after = new List<Rsolve.Core.Check>
            {
                Rsolve.Core.Check.Of("Espace C:", HealthLevel.Good, "40 Go libres (33 %)."),
                Rsolve.Core.Check.Of("Pilotes", HealthLevel.Good, "Tous les périphériques ont un pilote."),
                Rsolve.Core.Check.Of("Antivirus", HealthLevel.Good, "Defender actif."),
                Rsolve.Core.Check.Of("Disque", HealthLevel.Good, "disque 1"),
                Rsolve.Core.Check.Of("Disque", HealthLevel.Good, "disque 2"),
                Rsolve.Core.Check.Of("Batterie", HealthLevel.Unknown, "Illisible."),
            };
            var better = Rsolve.Core.Check.Improvements(before, after);
            Check(better.Count == 2, "deux améliorations (espace, pilotes), obtenu " + better.Count);
            Check(better.Any(b => b.area == "Espace C:" && b.after.StartsWith("40 Go")), "espace libéré repris avec avant / après");
            Check(!better.Any(b => b.area == "Antivirus"), "déjà OK : pas une amélioration");
            Check(!better.Any(b => b.area == "Disque"), "domaine en double : ignoré (on ne sait pas lequel est lequel)");
            Check(!better.Any(b => b.area == "Batterie"), "devenu illisible : pas une amélioration");
            Check(Rsolve.Core.Check.Improvements(null, after).Count == 0, "pas de premier bilan");
            Check(Rsolve.Core.Check.Headline(before) == "2 point(s) à traiter en priorité, 3 à surveiller", "phrase de synthèse");
            Check(Rsolve.Core.Check.Headline(new Rsolve.Core.Check[0]) == "Tout est en ordre", "synthèse vide");
        }
        static void Devices()
        {
            var codec = new[] { @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_10280A1F&REV_1000", @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_10280A1F" };
            var sst = new[] { @"PCI\VEN_8086&DEV_A0C8&SUBSYS_0A1F1028&REV_20", @"PCI\VEN_8086&DEV_A0C8&SUBSYS_0A1F1028", @"PCI\VEN_8086&DEV_A0C8&CC_040100", @"PCI\VEN_8086&DEV_A0C8&CC_0401" };
            var wifi = new[] { @"PCI\VEN_8086&DEV_2723&SUBSYS_00848086&REV_1A", @"PCI\VEN_8086&DEV_2723&SUBSYS_00848086" };

            // Prudence sur les mises à jour (le cas vécu : pilote son AMD proposé par Windows Update, qui coupe le son)
            var amdHdmi = new[] { @"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008" };
            var amdAcp = new[] { @"PCI\VEN_1022&DEV_15E2&SUBSYS_380817AA&REV_60" };
            Check(DeviceRules.UpdateCaution("MEDIA", amdHdmi, "AMD High Definition Audio Device", true, true) != null, "son AMD (HDMI) qui marche : pas coché");
            Check(DeviceRules.UpdateCaution("Media", amdHdmi, "AMD High Definition Audio Device", true, false) != null, "son AMD même non facultatif : pas coché");
            Check(DeviceRules.UpdateCaution("SYSTEM", amdAcp, "AMD Audio CoProcessor", true, false) != null, "coprocesseur audio AMD : pas coché");
            Check(DeviceRules.UpdateCaution("SoftwareComponent", new[] { @"SWC\VEN_1022&AID_0001" }, "AMD Audio Effects Component", true, false) != null, "composant audio AMD : pas coché");
            Check(DeviceRules.UpdateCaution("MEDIA", codec, "Realtek Audio", false, true) == null, "son sans pilote : on en installe un");
            Check(DeviceRules.UpdateCaution("Firmware", new[] { @"UEFI\RES_{abc}" }, "System Firmware", false, false) != null, "BIOS : jamais coché, même sans pilote");
            Check(DeviceRules.UpdateCaution("SCSIAdapter", new[] { @"PCI\VEN_1022&DEV_7901" }, "AMD SATA Controller", true, false) != null, "contrôleur de disque : pas coché");
            Check(DeviceRules.UpdateCaution("Display", new[] { @"PCI\VEN_1002&DEV_73BF" }, "AMD Radeon RX 6800", true, false) != null, "carte graphique : par le fabricant");
            Check(DeviceRules.UpdateCaution("Net", wifi, "Intel Wi-Fi 6 AX201", true, true) != null, "Wi-Fi facultatif : pas coché");
            Check(DeviceRules.UpdateCaution("Net", wifi, "Intel Wi-Fi 6 AX201", true, false) == null, "Wi-Fi proposé d'office par Windows : coché");
            Check(DeviceRules.CatalogSkips("MEDIA", amdHdmi, "AMD High Definition Audio Device"), "Catalogue : pas de son");
            Check(DeviceRules.CatalogSkips("SYSTEM", amdAcp, "AMD SMBus"), "Catalogue : pas de chipset");
            Check(DeviceRules.CatalogSkips("HDC", new[] { @"PCI\VEN_8086&DEV_A352" }, "Intel SATA"), "Catalogue : pas de stockage");
            Check(!DeviceRules.CatalogSkips("NET", wifi, "Intel Wi-Fi 6 AX201"), "Catalogue : Wi-Fi autorisé");
            Check(!DeviceRules.CatalogSkips("BLUETOOTH", new[] { @"USB\VID_8087&PID_0026" }, "Intel Wireless Bluetooth"), "Catalogue : Bluetooth autorisé");

            // Contrôle après installation
            Check(DeviceRules.WorseAfterInstall(true, 0, true, 0, 2, 2, false) == null, "tout va bien après");
            Check(DeviceRules.WorseAfterInstall(true, 0, true, 10, 2, 2, false) != null, "code 10 après : pire");
            Check(DeviceRules.WorseAfterInstall(true, 0, true, 14, 2, 0, true) == null, "redémarrage demandé : on attend");
            Check(DeviceRules.WorseAfterInstall(true, 0, false, 0, 2, 2, false) != null, "disparu après : pire");
            Check(DeviceRules.WorseAfterInstall(true, 0, true, 0, 2, 0, false) != null, "plus de sortie son : pire");
            Check(DeviceRules.WorseAfterInstall(true, 0, true, 0, -1, -1, false) == null, "sorties son inconnues : pas de conclusion");
            Check(DeviceRules.WorseAfterInstall(true, 28, true, 0, 0, 1, false) == null, "pilote manquant installé : mieux");
            Check(DeviceRules.IsPublishedInfName("oem12.inf") && DeviceRules.IsPublishedInfName("hdaudio.inf"), "noms de paquets valides");
            Check(!DeviceRules.IsPublishedInfName(@"..\oem1.inf") && !DeviceRules.IsPublishedInfName(@"C:\x\a.inf") && !DeviceRules.IsPublishedInfName("a.exe"), "noms de paquets refusés");

            // Familles
            Check(DeviceRules.IsKind(DeviceKind.Son, "MEDIA", codec, null, "Realtek Audio"), "puce Realtek = son");
            Check(DeviceRules.IsKind(DeviceKind.Son, "SYSTEM", sst, null, "Intel® Smart Sound Technology for Digital Microphones"), "Intel Smart Sound = son");
            Check(DeviceRules.IsKind(DeviceKind.Son, "SYSTEM", new[] { @"PCI\VEN_8086&DEV_A348&SUBSYS_0" }, new[] { @"PCI\VEN_8086&DEV_A348&CC_0403" }, "Contrôleur High Definition Audio"), "contrôleur HD Audio (classe Système) = son");
            Check(!DeviceRules.IsKind(DeviceKind.Son, "AUDIOENDPOINT", new[] { @"SWD\MMDEVAPI\{0.0.0.00000000}.{abc}" }, null, "Haut-parleurs"), "sortie logicielle : pas du matériel");
            Check(DeviceRules.IsKind(DeviceKind.Reseau, "NET", wifi, null, "Intel Wi-Fi 6 AX201"), "carte Wi-Fi = réseau");
            Check(!DeviceRules.IsKind(DeviceKind.Reseau, "NET", new[] { "ms_ndiswanip" }, null, "WAN Miniport (IP)"), "carte virtuelle ignorée");
            Check(!DeviceRules.IsKind(DeviceKind.Reseau, "NET", new[] { @"BTH\MS_BTHPAN" }, null, "Bluetooth Device (Personal Area Network)"), "réseau Bluetooth : pas le Wi-Fi");
            Check(DeviceRules.IsKind(DeviceKind.Bluetooth, "BLUETOOTH", new[] { @"USB\VID_8087&PID_0026&REV_0002" }, null, "Intel Wireless Bluetooth"), "puce Bluetooth");
            Check(!DeviceRules.IsKind(DeviceKind.Bluetooth, "BLUETOOTH", new[] { @"BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&0001" }, null, "Casque"), "appareil appairé : pas la puce");
            Check(DeviceRules.IsKind(DeviceKind.Saisie, "MOUSE", new[] { @"HID\VEN_ELAN&DEV_0001&Col01" }, null, "Pavé tactile"), "pavé tactile intégré");
            Check(!DeviceRules.IsKind(DeviceKind.Saisie, "MOUSE", new[] { @"USB\VID_046D&PID_C52B" }, null, "Souris USB"), "souris USB branchée un jour : ignorée");
            Check(DeviceRules.IsInternal(codec) && DeviceRules.IsInternal(sst) && !DeviceRules.IsInternal(new[] { @"USB\VID_046D&PID_0A44" }), "bus internes reconnus");
            Check(DeviceRules.IsAudioController(sst, null) && !DeviceRules.IsAudioController(codec, null), "contrôleur audio / puce son");
            Check(DeviceRules.IsAudioOutput(codec) && !DeviceRules.IsAudioOutput(sst), "puce son = sortie");

            // Codes d'erreur
            Check(DeviceRules.NeedsDriver(28) && !DeviceRules.NeedsDriver(10), "code 28 : pilote à trouver");
            Check(DeviceRules.ReinstallHelps(43) && DeviceRules.ReinstallHelps(10) && !DeviceRules.ReinstallHelps(22) && !DeviceRules.ReinstallHelps(28), "codes où la réinstallation aide");
            Check(DeviceRules.RollbackHelps(52) && !DeviceRules.RollbackHelps(28), "codes où le pilote d'avant aide");
            Check(DeviceRules.ProblemText(22).StartsWith("Désactivé"), "texte du code 22");

            // Formes d'identifiants
            var forms = DeviceRules.IdForms(codec[0]);
            Check(forms.Count == 3 && forms[1] == codec[1] && forms[2] == @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256", "formes : complète, sans révision, sans modèle");
            Check(DeviceRules.IdForms(@"USB\VID_8087&PID_0029&REV_0001").Last() == @"USB\VID_8087&PID_0029", "USB sans révision");

            // Paquets .inf
            var dell = "[Version]\r\nProvider=%Rtk%\r\nDriverVer = 05/12/2023,6.0.9573.1\r\n[Realtek.NTamd64]\r\n%RtkHDA% = Inst, HDAUDIO\\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_10280A1F\r\n[Strings]\r\nRtk = \"Realtek Semiconductor Corp.\"\r\n";
            var hp = "[Models]\r\n%RtkHDA% = Inst, HDAUDIO\\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_103C8724\r\n";
            var generic = "[Models]\r\n%RtkHDA% = Inst, HDAUDIO\\FUNC_01&VEN_10EC&DEV_0256\r\n";
            Check(DeviceRules.InfMatch(dell, codec, true) == codec[1], "paquet Dell sur PC Dell : accepté (modèle exact)");
            Check(DeviceRules.InfMatch(hp, codec, false) == null, "paquet HP sur PC Dell : refusé (le DEV_0256 d'un autre modèle ne compte pas)");
            Check(DeviceRules.InfMatch(generic, codec, false) != null, "paquet générique : accepté pour un périphérique quelconque");
            Check(DeviceRules.InfMatch(generic, codec, true) == null, "paquet générique : refusé pour le son");
            Check(DeviceRules.InfMatch(generic, new[] { @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256" }, true) != null, "son sans modèle connu : paquet générique accepté");
            var ids = DeviceRules.InfIds(dell);
            Check(ids.Contains(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256&SUBSYS_10280A1F") && !ids.Contains(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256"), "identifiants du .inf lus exactement");
            Check(DeviceRules.InfIds("[Models]\r\n%Kbd% = Kbd_Inst, *PNP0303 ; clavier").Contains("*PNP0303"), "identifiant *PNP lu");
            var (date, version) = DeviceRules.ParseDriverVer(dell);
            Check(version == "6.0.9573.1" && date == new DateTime(2023, 5, 12), "DriverVer lu");
            Check(DeviceRules.ParseProvider(dell) == "Realtek Semiconductor Corp.", "fabricant lu via [Strings]");
            Check(DeviceRules.ParseProvider("Provider = Intel\r\n") == "Intel", "fabricant direct");

            // Pilote d'avant
            var store = new[] { ("oem10.inf", "6.0.9500.1"), ("oem12.inf", "6.0.9573.1"), ("oem15.inf", "6.0.9600.1"), ("oem20.inf", "6.0.9550.1") };
            Check(DeviceRules.PickPrevious(store, s => s.Item2, s => s.Item1, "oem15.inf", "6.0.9600.1").Item1 == "oem12.inf", "version d'avant = la plus récente des plus anciennes");
            Check(DeviceRules.PickPrevious(store, s => s.Item2, s => s.Item1, "hdaudio.inf", "10.0.26100.1").Item1 == "oem15.inf", "pilote Windows en place : le plus récent du fabricant");
            Check(DeviceRules.PickPrevious(store, s => s.Item2, s => s.Item1, "oem10.inf", "6.0.9500.1").Item1 == null, "déjà la plus ancienne : rien");
            Check(DeviceRules.BaseId(codec) == codec[1].ToUpperInvariant(), "identifiant de base sans révision");

            // Sécurité de la réparation
            Check(!DeviceRules.SafeToReinstall("SCSIADAPTER", new[] { @"PCI\VEN_8086&DEV_A0D3" }, "Contrôleur NVMe"), "contrôleur de stockage jamais réinstallé");
            Check(!DeviceRules.SafeToReinstall("SYSTEM", new[] { @"PCI\VEN_8086&DEV_A0B0" }, "Port racine PCI Express"), "port PCI Express jamais réinstallé");
            Check(DeviceRules.SafeToReinstall("SYSTEM", sst, "Intel Smart Sound Technology"), "contrôleur audio de la classe Système : autorisé");
            Check(DeviceRules.SafeToReinstall("NET", wifi, "Wi-Fi"), "carte Wi-Fi : autorisé");
            Check(DeviceRules.IsSpecificId(@"PCI\VEN_8086&DEV_A0C8") && DeviceRules.IsSpecificId(@"ACPI\SYNA2393") && DeviceRules.IsSpecificId(@"HID\VEN_ELAN&DEV_0001"), "identifiants précis");
            Check(!DeviceRules.IsSpecificId(@"PCI\CC_0403") && !DeviceRules.IsSpecificId(@"HDAUDIO\FUNC_01") && !DeviceRules.IsSpecificId("*PNP0303") && !DeviceRules.IsSpecificId(@"ACPI\PNP0C0A"), "classes génériques refusées");
        }
    }
}
