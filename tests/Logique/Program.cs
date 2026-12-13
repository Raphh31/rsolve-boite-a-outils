using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.Perf;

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
            Run("Règles de sécurité", Safety);
            Console.WriteLine(_ok + " vérification(s) réussie(s), " + _ko + " échec(s).");
            return _ko == 0 ? 0 : 1;
        }

        static void Run(string name, Action test)
        {
            try { test(); }
            catch (Exception ex) { _ko++; Console.WriteLine("ÉCHEC : " + name + " a planté : " + ex); }
        }

        // ------------------------------------------------------------------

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
        }
    }
}
