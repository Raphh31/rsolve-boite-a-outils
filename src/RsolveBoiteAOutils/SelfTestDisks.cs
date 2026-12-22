using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Rsolve.Core;
using Rsolve.Disks;
using SecureTemp = RsolvePilotes.Infra.SecureTemp;

namespace Rsolve
{
    /// <summary>
    /// Essais qui ÉCRIVENT sur des disques, faits uniquement sur des disques virtuels créés pour l'occasion (fichiers .vhdx
    /// dans un dossier temporaire, supprimés à la fin) : « --autotest-disques resultat.txt ».
    /// Clone vers plus grand et plus petit, MBR et GPT, puis compare chaque fichier. Lancé par GitHub à chaque modification.
    /// </summary>
    static class SelfTestDisks
    {
        static string _dir;
        static readonly List<string> Files = new List<string>();

        public static async Task RunAsync(Action<string, Func<Task<string>>> test)
        {
            _dir = SecureTemp.NewDirectory("rsolve-vhd");
            try
            {
                int src = -1;
                char data = '\0';
                Dictionary<string, string> hashes = null;

                test("Disque virtuel GPT « Windows » (3 Go)", async () =>
                {
                    src = await Create("source", 3000);
                    data = BootRepair.FreeLetter();
                    await Dp(src, "convert gpt noerr", "create partition efi size=100", "format quick fs=fat32 label=EFI", "create partition msr size=16",
                        "create partition primary size=1500", "format quick fs=ntfs label=Windows", "assign letter=" + data,
                        "create partition primary size=300", "format quick fs=ntfs label=Recup", "set id=de94bba4-06d1-4d40-a16a-bfd50179d6ac override", "gpt attributes=0x8000000000000001");
                    var part = Layout(src).Parts.First(p => p.Kind == "Récupération");
                    hashes = Fill(data + ":\\", 250, 1);
                    Directory.CreateDirectory(data + @":\Windows\System32\config");
                    Directory.CreateDirectory(data + @":\Windows\System32\Recovery");
                    File.WriteAllText(data + @":\Windows\System32\config\SYSTEM", "essai");
                    File.WriteAllText(data + @":\Windows\System32\Recovery\ReAgent.xml", "<WinreLocation path=\"\\Recovery\\WindowsRE\" id=\"0\" offset=\"" + part.Offset + "\" guid=\"{0}\"/>");
                    return hashes.Count + " fichiers, récupération à " + part.Offset;
                });

                int big = -1;
                test("Clonage vers un disque plus grand, C: agrandi, vérifié", async () =>
                {
                    big = await Create("grand", 6000);
                    var before = Layout(src);
                    var c = await Clone(src, big, grow: true, verify: true);
                    var after = Layout(big);
                    var main = after.Parts.First(p => p.Kind == "Données");
                    if (main.Size < 5000L * 1024 * 1024) throw new Exception("partition principale pas agrandie : " + main.Size);
                    var root = Letter(after, main);
                    if (new DriveInfo(root).TotalSize < 5000L * 1024 * 1024) throw new Exception("système de fichiers pas agrandi : " + new DriveInfo(root).TotalSize);
                    Same(hashes, root);
                    var rec = after.Parts.First(p => p.Kind == "Récupération");
                    if (rec.Size != before.Parts.First(p => p.Kind == "Récupération").Size) throw new Exception("récupération : taille changée");
                    var xml = File.ReadAllText(root + @"Windows\System32\Recovery\ReAgent.xml");
                    if (!xml.Contains("offset=\"" + rec.Offset + "\"")) throw new Exception("ReAgent.xml pas corrigé : " + xml);
                    var ids = Wmi.Str(main.Wmi, "Guid");
                    if (ids.Length == 0 || ids != Wmi.Str(before.Parts.First(p => p.Kind == "Données").Wmi, "Guid")) throw new Exception("identifiant de partition changé");
                    return Fmt.Size(c.CopiedBytes) + " copiés sur " + Fmt.Size(c.SourceSize) + ", " + hashes.Count + " fichiers identiques";
                });

                test("Clonage vers un disque plus petit, partitions resserrées", async () =>
                {
                    // On part du grand clone : C: réduit, donc un trou avant la récupération placée tout au bout
                    var l = Layout(big);
                    var main = l.Parts.First(p => p.Kind == "Données");
                    await Dp(big, "select partition " + main.Number, "shrink desired=3800");
                    var small = await Create("petit", 2500);
                    var c = await Clone(big, small, grow: true, verify: false);
                    var after = Layout(small);
                    var root = Letter(after, after.Parts.First(p => p.Kind == "Données"));
                    Same(hashes, root);
                    var chk = Runner.Capture(Runner.Sys("chkdsk.exe"), root.TrimEnd('\\'), 120000);
                    if (!after.Parts.Any(p => p.Kind == "Récupération")) throw new Exception("récupération perdue");
                    await Detach("petit");
                    return Fmt.Size(c.CopiedBytes) + " copiés vers un disque de " + Fmt.Size(c.DestSize) + ", fichiers identiques";
                });

                test("Clonage d'un disque trop gros : refusé avec la taille manquante", async () =>
                {
                    var tiny = await Create("minuscule", 900);
                    var c = new DiskCloner(src >= 0 ? big : 0, tiny, _ => { }, (a, b) => { }, CancellationToken.None);
                    c.Prepare(Layout(big));
                    var p = c.Plan(true);
                    if (p.Problem == null) throw new Exception("aurait dû être refusé");
                    await Detach("minuscule");
                    return "il manque " + Fmt.Size(p.MissingBytes);
                });

                test("Réparation du démarrage sur le bon disque (bcdboot)", async () =>
                {
                    var l = Layout(big);
                    var root = Letter(l, l.Parts.First(p => p.Kind == "Données"));
                    // Juste ce dont bcdboot a besoin, repris du Windows de la machine
                    var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    CopyDir(Path.Combine(win, "Boot"), root + @"Windows\Boot");
                    var needed = new List<string> { @"System32\config\BCD-Template", @"System32\winload.efi", @"System32\winload.exe", @"System32\bootstr.dll", @"System32\ntoskrnl.exe" };
                    // Textes du menu de démarrage, dans chaque langue installée
                    foreach (var dir in Directory.GetDirectories(Path.Combine(win, "System32"), "??-??"))
                        foreach (var mui in new[] { "bootstr.dll.mui", "winload.efi.mui", "winload.exe.mui" })
                            needed.Add(@"System32\" + Path.GetFileName(dir) + "\\" + mui);
                    foreach (var f in needed.Where(f => File.Exists(Path.Combine(win, f))))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(root + "Windows\\" + f));
                        File.Copy(Path.Combine(win, f), root + "Windows\\" + f, true);
                    }
                    var log = "";
                    var (ok, message) = await BootRepair.RepairAsync(root + "Windows", s => log += s + " | ");
                    if (!ok) throw new Exception(message + " : " + log);
                    if (Layout(big).Parts.Any(p => p.Kind == "EFI" && p.Letter != '\0')) throw new Exception("la partition EFI a gardé une lettre");
                    return message;
                });

                test("Récupération déplacée au bout du disque pour agrandir C:", async () =>
                {
                    // Le cas classique après un clonage « simple » : C:, puis la récupération, puis tout l'espace libre
                    var d = await Create("recup", 3000);
                    var letter = BootRepair.FreeLetter();
                    await Dp(d, "convert gpt noerr", "create partition primary size=800", "format quick fs=ntfs label=Windows", "assign letter=" + letter,
                        "create partition primary size=300", "format quick fs=ntfs label=Recup", "set id=de94bba4-06d1-4d40-a16a-bfd50179d6ac override", "gpt attributes=0x8000000000000001");
                    var h = Fill(letter + ":\\", 60, 3);
                    var l = Layout(d);
                    var main = l.Parts.First(p => p.Kind == "Données");
                    var move = RecoveryMover.Find(l, main);
                    if (move == null) throw new Exception("situation non reconnue");
                    var log = new List<string>();
                    if (!await RecoveryMover.MoveAsync(l, main, move, log.Add)) throw new Exception(string.Join(" | ", log));
                    var after = Layout(d);
                    var c = after.Parts.First(p => p.Kind == "Données");
                    var r = after.Parts.First(p => p.Kind == "Récupération");
                    if (c.Size < 1900L * 1024 * 1024 || r.Offset < c.Offset + c.Size) throw new Exception("mauvaise disposition : " + c.Size + " / " + r.Offset);
                    Same(h, letter + ":\\");
                    return "C: passe de " + Fmt.Size(main.Size) + " à " + Fmt.Size(c.Size) + ", récupération recréée (" + Fmt.Size(r.Size) + ")";
                });

                test("Sauvegarde : dossier déplacé, fichier ouvert, contrôle", async () =>
                {
                    // Un « Windows » factice : Users\\Client avec ses Documents déplacés dans \\Mes docs (lus dans son registre)
                    var d = await Create("client", 1200);
                    var letter = BootRepair.FreeLetter();
                    await Dp(d, "convert gpt noerr", "create partition primary", "format quick fs=ntfs label=Client", "assign letter=" + letter);
                    var root = letter + ":\\";
                    var profile = root + @"Users\Client";
                    var bureau = Fill(profile + @"\Desktop\", 20, 4);
                    var docs = Fill(root + @"Mes docs\", 30, 5);
                    const string Hive = @"Software\RsolveEssai";
                    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Hive + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                    {
                        k.SetValue("Personal", root + "Mes docs", Microsoft.Win32.RegistryValueKind.ExpandString);
                        k.SetValue("Desktop", @"%USERPROFILE%\Desktop", Microsoft.Win32.RegistryValueKind.ExpandString);
                    }
                    Runner.Capture(Runner.Sys("reg.exe"), "save \"HKCU\\" + Hive + "\" \"" + profile + "\\NTUSER.DAT\" /y");
                    Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Hive, false);
                    var known = KnownFolders.Of(root, "Client");
                    if (!known.TryGetValue("Documents", out var where) || !where.EndsWith("Mes docs")) throw new Exception("dossier déplacé pas trouvé : " + string.Join(", ", known.Select(x => x.Key + "=" + x.Value)));

                    var dest = Path.Combine(_dir, "sauvegarde");
                    Directory.CreateDirectory(dest);
                    var log = new List<string>();
                    var job = new Modules.BackupJob { Root = root, Profiles = { "Client" }, RelPaths = { "Desktop", "Documents" }, Browsers = false, Mail = false, Apps = false, Dest = dest };
                    // Fichier tenu ouvert par « un logiciel » : seule la photo instantanée permet de le copier
                    var open = root + @"Mes docs\ouvert.txt";
                    File.WriteAllText(open, "contenu ouvert");
                    bool ok;
                    using (new FileStream(open, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        ok = await job.RunAsync(s => { lock (log) log.Add(s); });
                    if (!ok) throw new Exception(string.Join(" | ", log));
                    if (job.Missing.Count > 0) throw new Exception("manquants : " + string.Join(", ", job.Missing) + " | " + string.Join(" | ", log));
                    Same(bureau, job.Target + @"\Client\Bureau\");
                    Same(docs, job.Target + @"\Client\Documents\");
                    if (File.ReadAllText(job.Target + @"\Client\Documents\ouvert.txt") != "contenu ouvert") throw new Exception("fichier ouvert pas copié");

                    // Destination trop petite : refusée avant de commencer
                    var tiny = await Create("petite-cle", 45);
                    var l2 = BootRepair.FreeLetter();
                    await Dp(tiny, "create partition primary", "format quick fs=fat32 label=CLE", "assign letter=" + l2);
                    var refused = new Modules.BackupJob { Root = root, Profiles = { "Client" }, RelPaths = { "Desktop", "Documents" }, Browsers = false, Mail = false, Apps = false, Dest = l2 + ":\\" }.Prepare(null);
                    if (refused == null) throw new Exception("aurait dû refuser une clé trop petite");
                    return bureau.Count + docs.Count + 1 + " fichiers copiés et contrôlés, dont un ouvert · refus : " + refused;
                });

                test("Clonage d'un disque MBR de données (nouveaux identifiants)", async () =>
                {
                    var a = await Create("mbr", 700);
                    var letter = BootRepair.FreeLetter();
                    await Dp(a, "convert mbr noerr", "create partition primary", "format quick fs=ntfs label=Photos", "assign letter=" + letter);
                    var h = Fill(letter + ":\\", 60, 2);
                    var b = await Create("mbr2", 1400);
                    var c = await Clone(a, b, grow: true, verify: true);
                    var after = Layout(b);
                    var part = after.Parts.First(p => !p.IsUnallocated);
                    var root = Letter(after, part);
                    Same(h, root);
                    if (new DriveInfo(root).TotalSize < 1200L * 1024 * 1024) throw new Exception("pas agrandi");
                    if (Layout(a).IsOffline || after.IsOffline) throw new Exception("les deux disques devraient rester en ligne");
                    return Fmt.Size(c.CopiedBytes) + " copiés, les deux disques en ligne";
                });
            }
            finally
            {
                foreach (var f in Files.ToList()) try { await Detach(Path.GetFileNameWithoutExtension(f)); } catch { }
                SecureTemp.Delete(_dir);
            }
        }

        // ---------- Outils ----------

        static async Task<int> Create(string name, int megabytes)
        {
            var file = Path.Combine(_dir, name + ".vhdx");
            var r = await PartitionService.Diskpart("create vdisk file=\"" + file + "\" maximum=" + megabytes + " type=expandable", "select vdisk file=\"" + file + "\"", "attach vdisk");
            if (r.code != 0) throw new Exception(r.output.Trim());
            Files.Add(file);
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(500);
                var n = Runner.Capture(Runner.Sys(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -Command \"(Get-DiskImage -ImagePath '" + file + "').Number\"", 60000).Trim();
                if (!int.TryParse(n, out var number)) continue;
                // Double sécurité : seulement un disque virtuel, de la taille demandée
                var disk = Wmi.Query("SELECT * FROM MSFT_Disk WHERE Number=" + number, @"root\Microsoft\Windows\Storage").FirstOrDefault();
                if (disk == null || Wmi.Long(disk, "BusType") != 15 || Math.Abs((Wmi.Long(disk, "Size") ?? 0) - megabytes * 1048576L) > 16 * 1048576L)
                    throw new Exception("disque virtuel non reconnu (disque " + number + ")");
                return number;
            }
            throw new Exception("disque virtuel non attaché");
        }

        static async Task Detach(string name)
        {
            var file = Path.Combine(_dir, name + ".vhdx");
            await PartitionService.Diskpart("select vdisk file=\"" + file + "\"", "detach vdisk noerr");
            Files.Remove(file);
        }

        static async Task Dp(int disk, params string[] lines)
        {
            // Un disque qui revient en ligne met un instant à retrouver ses volumes
            if (Layout(disk).IsOffline)
            {
                await PartitionService.Diskpart("select disk " + disk, "online disk noerr", "attributes disk clear readonly noerr");
                await Task.Delay(4000);
            }
            var r = await PartitionService.Diskpart(new[] { "select disk " + disk, "online disk noerr", "attributes disk clear readonly noerr" }.Concat(lines).ToArray());
            if (r.code != 0) throw new Exception("diskpart : " + r.output.Trim());
        }

        static DiskLayout Layout(int n) => PartitionService.Read().First(d => d.Number == n);

        static string Letter(DiskLayout d, PartInfo p)
        {
            if (p.Letter != '\0') return p.Letter + ":\\";
            var c = BootRepair.FreeLetter();
            Dp(d.Number, "select partition " + p.Number, "assign letter=" + c).GetAwaiter().GetResult();
            return c + ":\\";
        }

        static async Task<DiskCloner> Clone(int a, int b, bool grow, bool verify)
        {
            var log = new List<string>();
            var c = new DiskCloner(a, b, s => { lock (log) log.Add(s); }, (x, y) => { }, CancellationToken.None);
            c.Prepare(Layout(a));
            var plan = c.Plan(grow);
            if (plan.Problem != null) throw new Exception(plan.Problem);
            var prep = await PartitionService.Diskpart("select disk " + b, "online disk noerr", "attributes disk clear readonly noerr", "clean", "offline disk");
            if (prep.code != 0) throw new Exception(prep.output);
            if (!c.Run(plan, !c.HasWindows, verify)) throw new Exception("arrêté : " + string.Join(" | ", log));
            await c.FinishAsync(plan, !c.HasWindows, false);
            if (Layout(b).IsOffline) throw new Exception("clone hors ligne : " + string.Join(" | ", log));
            return c;
        }

        /// <summary>Fichiers au hasard, dont une partie supprimée pour fragmenter. Retourne chemin relatif → empreinte.</summary>
        static Dictionary<string, string> Fill(string root, int count, int seed)
        {
            var rnd = new Random(seed);
            var hashes = new Dictionary<string, string>();
            for (int i = 0; i < count; i++)
            {
                var rel = "dossier" + i % 9 + "\\fichier é" + i + ".bin";
                Directory.CreateDirectory(Path.GetDirectoryName(root + rel));
                var b = new byte[rnd.Next(1, i % 10 == 0 ? 6000000 : 200000)];
                rnd.NextBytes(b);
                File.WriteAllBytes(root + rel, b);
                hashes[rel] = Hash(root + rel);
            }
            foreach (var rel in hashes.Keys.Where((_, i) => i % 3 == 0).ToList()) { File.Delete(root + rel); hashes.Remove(rel); }
            return hashes;
        }

        static void Same(Dictionary<string, string> expected, string root)
        {
            foreach (var kv in expected)
            {
                if (!File.Exists(root + kv.Key)) throw new Exception("fichier manquant : " + kv.Key);
                if (Hash(root + kv.Key) != kv.Value) throw new Exception("contenu différent : " + kv.Key);
            }
        }

        static string Hash(string f) { using (var s = File.OpenRead(f)) using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(s)); }

        static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) try { File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true); } catch { }
            foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }
    }
}
