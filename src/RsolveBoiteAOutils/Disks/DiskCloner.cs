using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>
    /// Clonage d'un disque. Sur les partitions NTFS, seules les zones utilisées sont copiées (un disque de 1 To rempli à
    /// 200 Go se clone en 200 Go) ; tout le reste (EFI, récupération, BitLocker, Linux…) est copié en entier.
    /// La table de partitions est réécrite à la bonne taille, sur un disque plus grand comme plus petit.
    /// Rien n'est jamais écrit sur la source.
    /// </summary>
    public class DiskCloner
    {
        public class Part
        {
            public DiskTable.Entry Entry;
            public PartInfo Info;                 // lettre, nom, système de fichiers (peut manquer)
            public string VolumePath;             // « \\?\Volume{…}\ »
            public string Label => Info != null ? Info.Title : Entry.Name.Length > 0 ? Entry.Name : "partition " + (Entry.Slot + 1);
        }

        readonly int _src, _dst;
        readonly Action<string> _log;
        readonly Action<double, string> _progress;
        readonly CancellationToken _ct;

        public int Sector { get; private set; }
        public long SourceSize { get; private set; }
        public long DestSize { get; private set; }
        public DiskTable Table { get; private set; }
        public List<Part> Parts { get; } = new List<Part>();
        /// <summary>Partition qui contient Windows (ou la plus grande partition de données).</summary>
        public Part Main { get; private set; }
        public bool HasWindows { get; private set; }
        /// <summary>Secteurs illisibles sur la source, remplacés par des zéros.</summary>
        public long BadBytes { get; private set; }
        public long CopiedBytes { get; private set; }

        public DiskCloner(int source, int destination, Action<string> log, Action<double, string> progress, CancellationToken ct)
        {
            _src = source; _dst = destination; _log = log; _progress = progress; _ct = ct;
        }

        /// <summary>Lit les deux disques. Lève une exception avec un message clair si le clonage n'a pas de sens.</summary>
        public void Prepare(DiskLayout source)
        {
            if (_src == _dst) throw new InvalidOperationException("la source et la destination sont le même disque.");
            var s1 = Native.LogicalSectorSize(_src) ?? 512;
            var s2 = Native.LogicalSectorSize(_dst) ?? 512;
            if (s1 != s2)
                throw new InvalidOperationException("le disque source utilise des secteurs de " + s1 + " octets et la destination de " + s2
                    + ". Le résultat serait illisible : passe par « Capturer » puis « Restaurer » une image, partition par partition.");
            Sector = s1;
            SourceSize = Native.DiskLength(_src) ?? source.Size;
            DestSize = Native.DiskLength(_dst) ?? 0;
            if (DestSize <= 0) throw new InvalidOperationException("taille du disque de destination illisible.");
            SourceSize -= SourceSize % Sector;
            DestSize -= DestSize % Sector;

            using (var h = Native.OpenRaw(_src, false))
                Table = DiskTable.Read((lba, n) => ReadBytes(h, lba * Sector, n * Sector), Sector, SourceSize / Sector);

            foreach (var e in Table.Entries)
            {
                var info = source.Parts.FirstOrDefault(p => !p.IsUnallocated && p.Offset == e.Start * Sector);
                string volume = null;
                if (info?.Wmi != null && Wmi.Raw(info.Wmi, "AccessPaths") is string[] paths)
                    volume = paths.FirstOrDefault(p => p.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase));
                Parts.Add(new Part { Entry = e, Info = info, VolumePath = volume });
            }
            var win = Parts.FirstOrDefault(p => p.VolumePath != null && File.Exists(p.VolumePath + @"Windows\System32\config\SYSTEM"));
            HasWindows = win != null || Parts.Any(p => p.Entry.Type == DiskTable.EfiType);
            Main = win ?? Parts.Where(p => p.Entry.Type == DiskTable.DataType || p.Entry.MbrType == 7).OrderByDescending(p => p.Entry.Sectors).FirstOrDefault();
        }

        public ClonePlan Plan(bool grow) => ClonePlan.Make(Table, DestSize / Sector, Main?.Entry.Slot ?? -1, grow);

        class Region { public long From, To, Length; public string Name; }

        /// <summary>
        /// Copie tout. À la fin, le disque de destination est complet mais hors ligne. Retourne faux si l'utilisateur a arrêté.
        /// verify : relit les deux disques et compare.
        /// </summary>
        public bool Run(ClonePlan plan, bool newIds, bool verify)
        {
            var locks = new List<SafeFileHandle>();
            try
            {
                // Volumes de la source verrouillés pendant la copie : personne n'écrit dessus, l'image est cohérente
                var regions = new List<Region>();
                foreach (var m in plan.Moves)
                {
                    var part = Parts.First(p => p.Entry.Slot == m.From.Slot);
                    regions.AddRange(RegionsOf(part, m, locks));
                }
                // Disque MBR : programme de démarrage et zone avant la première partition (certains chargeurs y sont)
                if (!Table.IsGpt)
                {
                    var first = Table.Entries.Min(e => e.Start);
                    var head = Math.Min(first, 2048) * Sector - Sector;
                    if (head > 0) regions.Insert(0, new Region { From = Sector, To = Sector, Length = head, Name = "zone de démarrage" });
                }

                long total = regions.Sum(r => r.Length);
                _log("À copier : " + Fmt.Size(total) + (total < SourceSize * 0.9 ? " (seulement les zones utilisées, sur " + Fmt.Size(SourceSize) + ")" : "") + ".");
                using (var hs = Native.OpenRaw(_src, false))
                using (var hd = Native.OpenRaw(_dst, true))
                {
                    if (!Copy(hs, hd, regions, total)) return false;
                    if (verify && !Compare(hs, hd, regions, total)) return false;

                    // La table en dernier : si la copie est interrompue, le disque reste vierge au lieu d'avoir l'air bon
                    foreach (var (lba, data) in plan.Result(Table, newIds, Guid.NewGuid).Build(DestSize / Sector)) WriteBytes(hd, lba * Sector, data);
                    Native.SimpleIoctl(hd, Native.IOCTL_DISK_UPDATE_PROPERTIES);
                }
                return true;
            }
            finally { foreach (var h in locks) h.Dispose(); }
        }

        IEnumerable<Region> RegionsOf(Part part, ClonePlan.Move m, List<SafeFileHandle> locks)
        {
            long from = m.From.Start * Sector, to = m.To.Start * Sector, size = m.From.Sectors * Sector;
            if (m.From.Type == DiskTable.MsrType) yield break;   // réservée Microsoft : toujours vide
            List<(long offset, long length)> used = null;
            if (part.VolumePath != null)
            {
                var h = Native.TryOpenVolume(part.VolumePath);
                if (h != null)
                {
                    locks.Add(h);
                    var locked = false;
                    for (int i = 0; i < 6 && !locked; i++) { locked = Native.SimpleIoctl(h, Native.FSCTL_LOCK_VOLUME); if (!locked) Thread.Sleep(500); }
                    if (!locked && !Env.IsWinPE)
                        throw new InvalidOperationException("« " + part.Label + " » est utilisé par un programme. Ferme les fichiers et les fenêtres ouvertes dessus (l'antivirus peut aussi y travailler), puis réessaie.");
                    if (!locked) _log("Attention : « " + part.Label + " » n'a pas pu être verrouillé. Ne touche à rien sur ce disque pendant la copie.");
                    try
                    {
                        byte[] boot;
                        using (var raw = Native.OpenRaw(_src, false)) boot = ReadBytes(raw, from, Math.Max(Sector, 512));
                        var ntfs = UsedMap.Ntfs(boot);
                        if (ntfs.HasValue && ntfs.Value.clusters * ntfs.Value.clusterSize <= size)
                        {
                            var map = Native.VolumeBitmap(h);
                            if (map.HasValue && Math.Abs(map.Value.clusters - ntfs.Value.clusters) <= 1)
                                used = UsedMap.Extents(map.Value.bitmap, Math.Min(map.Value.clusters, ntfs.Value.clusters), ntfs.Value.clusterSize, size);
                        }
                    }
                    catch (IOException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            if (used == null) used = new List<(long, long)> { (0, size) };
            // Le premier secteur (secteur de démarrage) est toujours dans la carte : cluster 0 occupé
            foreach (var (o, l) in used) yield return new Region { From = from + o, To = to + o, Length = l, Name = part.Label };
        }

        // ---------- Copie ----------

        const int Block = 4 * 1024 * 1024;

        class Chunk { public IntPtr Buffer; public int Length; public long To; }

        /// <summary>Lecture et écriture en même temps, avec quelques blocs d'avance : on va à la vitesse du plus lent des deux disques, pas de leur somme.</summary>
        bool Copy(SafeFileHandle hs, SafeFileHandle hd, List<Region> regions, long total)
        {
            const int Ahead = 6;
            var free = new BlockingCollection<IntPtr>();
            var ready = new BlockingCollection<Chunk>(Ahead);
            var buffers = Enumerable.Range(0, Ahead).Select(_ => Native.AllocAligned(Block)).ToList();
            if (buffers.Any(b => b == IntPtr.Zero)) throw new OutOfMemoryException("mémoire insuffisante.");
            foreach (var b in buffers) free.Add(b);
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct))
            {
                var name = "";
                var reader = Task.Run(() =>
                {
                    try
                    {
                        foreach (var r in regions)
                        {
                            name = r.Name;
                            for (long o = 0; o < r.Length; )
                            {
                                var buffer = free.Take(stop.Token);
                                int len = (int)Math.Min(Block, r.Length - o);
                                if (!ReadAt(hs, r.From + o, buffer, len)) BadBytes += ReadSlowly(hs, r.From + o, buffer, len);
                                ready.Add(new Chunk { Buffer = buffer, Length = len, To = r.To + o }, stop.Token);
                                o += len;
                            }
                        }
                    }
                    finally { ready.CompleteAdding(); }
                });
                try
                {
                    var clock = Stopwatch.StartNew();
                    var last = 0L;
                    foreach (var c in ready.GetConsumingEnumerable(stop.Token))
                    {
                        if (!Native.SetFilePointerEx(hd, c.To, out _, 0) || !Native.WriteFile(hd, c.Buffer, c.Length, out var put, IntPtr.Zero) || put != c.Length)
                            throw new IOException("écriture impossible sur le nouveau disque à " + Fmt.Size(c.To) + " (code " + Marshal.GetLastWin32Error() + ") : disque ou câble défectueux.");
                        CopiedBytes += c.Length;
                        free.Add(c.Buffer);
                        if (clock.ElapsedMilliseconds - last > 300) { last = clock.ElapsedMilliseconds; Report("Copie de " + name, CopiedBytes, total, clock.Elapsed); }
                    }
                    reader.Wait();
                    Report("Copie", CopiedBytes, total, clock.Elapsed);
                    if (BadBytes > 0)
                        _log("Attention : " + Fmt.Num(BadBytes / Sector) + " secteur(s) illisible(s) sur la source, remplacés par des zéros. Des fichiers peuvent être abîmés : ne réutilise pas l'ancien disque.");
                    return true;
                }
                catch (OperationCanceledException) { return false; }
                catch (AggregateException ex) when (ex.GetBaseException() is OperationCanceledException) { return false; }
                catch (AggregateException ex) { throw new IOException(ex.GetBaseException().Message, ex.GetBaseException()); }
                finally
                {
                    stop.Cancel();
                    try { reader.Wait(); } catch { }
                    foreach (var b in buffers) Native.FreeAligned(b);
                }
            }
        }

        /// <summary>Relit chaque bloc sur les deux disques et compare. Les zones illisibles de la source sont ignorées.</summary>
        bool Compare(SafeFileHandle hs, SafeFileHandle hd, List<Region> regions, long total)
        {
            _log("Vérification : relecture des deux disques…");
            IntPtr a = Native.AllocAligned(Block), b = Native.AllocAligned(Block);
            try
            {
                var clock = Stopwatch.StartNew();
                long done = 0, last = 0;
                foreach (var r in regions)
                    for (long o = 0; o < r.Length; )
                    {
                        if (_ct.IsCancellationRequested) return false;
                        int len = (int)Math.Min(Block, r.Length - o);
                        var ta = Task.Run(() => ReadAt(hs, r.From + o, a, len));
                        var okB = ReadAt(hd, r.To + o, b, len);
                        if (!okB) throw new IOException("le nouveau disque ne se relit pas à " + Fmt.Size(r.To + o) + " : il est défectueux, ou son boîtier.");
                        if (ta.Result && memcmp(a, b, (UIntPtr)len) != 0)
                            throw new IOException("différence trouvée à " + Fmt.Size(r.To + o) + " entre les deux disques : nouveau disque, câble ou mémoire vive défectueux.");
                        o += len;
                        done += len;
                        if (clock.ElapsedMilliseconds - last > 300) { last = clock.ElapsedMilliseconds; Report("Vérification", done, total, clock.Elapsed); }
                    }
                _log("Vérification terminée : les deux disques sont identiques.");
                return true;
            }
            finally { Native.FreeAligned(a); Native.FreeAligned(b); }
        }

        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int memcmp(IntPtr a, IntPtr b, UIntPtr count);

        void Report(string what, long done, long total, TimeSpan elapsed)
        {
            var speed = done / Math.Max(0.1, elapsed.TotalSeconds);
            var left = TimeSpan.FromSeconds((total - done) / Math.Max(1, speed));
            _progress(total > 0 ? 100.0 * done / total : 100, what + " : " + Fmt.Size(done) + " / " + Fmt.Size(total) + "  ·  " + (speed / 1_000_000).ToString("0") + " Mo/s  ·  reste "
                      + (left.TotalHours >= 1 ? (int)left.TotalHours + " h " : "") + (left.TotalMinutes >= 1 ? left.Minutes + " min" : left.Seconds + " s"));
        }

        static bool ReadAt(SafeFileHandle h, long offset, IntPtr buffer, int len)
            => Native.SetFilePointerEx(h, offset, out _, 0) && Native.ReadFile(h, buffer, len, out var got, IntPtr.Zero) && got == len;

        static byte[] ReadBytes(SafeFileHandle h, long offset, int len)
        {
            var p = Native.AllocAligned(len);
            try
            {
                if (!ReadAt(h, offset, p, len)) throw new IOException("lecture impossible à " + Fmt.Size(offset) + " (code " + Marshal.GetLastWin32Error() + ").");
                var b = new byte[len];
                Marshal.Copy(p, b, 0, len);
                return b;
            }
            finally { Native.FreeAligned(p); }
        }

        static void WriteBytes(SafeFileHandle h, long offset, byte[] data)
        {
            var p = Native.AllocAligned(data.Length);
            try
            {
                Marshal.Copy(data, 0, p, data.Length);
                if (!Native.SetFilePointerEx(h, offset, out _, 0) || !Native.WriteFile(h, p, data.Length, out var put, IntPtr.Zero) || put != data.Length)
                    throw new IOException("écriture de la table de partitions impossible (code " + Marshal.GetLastWin32Error() + ").");
            }
            finally { Native.FreeAligned(p); }
        }

        /// <summary>Zone abîmée : relue en morceaux de 64 Ko puis secteur par secteur, pour ne perdre que ce qui est vraiment illisible.</summary>
        long ReadSlowly(SafeFileHandle h, long offset, IntPtr buffer, int len)
        {
            const int Small = 64 * 1024;
            long bad = 0;
            var zeros = new byte[Sector];
            for (int o = 0; o < len; o += Small)
            {
                if (_ct.IsCancellationRequested) return bad;
                int clen = Math.Min(Small, len - o);
                if (ReadAt(h, offset + o, IntPtr.Add(buffer, o), clen)) continue;
                for (int so = 0; so < clen; so += Sector)
                {
                    var p = IntPtr.Add(buffer, o + so);
                    if (ReadAt(h, offset + o + so, p, Sector)) continue;
                    // Disque débranché ou mort d'un coup : surtout ne pas remplir tout le reste du clone de zéros
                    if (SurfaceRules.IsGone(Marshal.GetLastWin32Error()))
                        throw new IOException("le disque source ne répond plus à " + Fmt.Size(offset + o + so) + " (débranché, dock coupé ou disque mort). Rien n'est utilisable sur le nouveau disque : rebranche et recommence.");
                    Marshal.Copy(zeros, 0, p, Sector);
                    bad += Sector;
                }
            }
            if (bad > 0) _log("Secteurs illisibles vers " + Fmt.Size(offset) + " : " + Fmt.Num(bad / Sector) + " remplacé(s) par des zéros.");
            return bad;
        }

        // ---------- Après la copie ----------

        /// <summary>
        /// Remet le nouveau disque en ligne, agrandit le système de fichiers et corrige l'emplacement de la récupération.
        /// La source est mise hors ligne avant : deux disques avec le même identifiant ne peuvent pas être en ligne
        /// ensemble, Windows changerait celui du clone et il ne démarrerait plus.
        /// keepSourceOnline : à la fin, la source revient en ligne et le clone reste hors ligne (clonage depuis un PC sous Windows).
        /// </summary>
        public async Task FinishAsync(ClonePlan plan, bool newIds, bool keepSourceOnline)
        {
            if (!newIds) await PartitionService.Diskpart("select disk " + _src, "offline disk noerr");
            try
            {
                await PartitionService.Diskpart("rescan");
                var on = await PartitionService.Diskpart("select disk " + _dst, "online disk noerr", "attributes disk clear readonly noerr");
                await Task.Delay(3000);
                var layout = (await Task.Run(() => PartitionService.Read())).FirstOrDefault(d => d.Number == _dst);
                if (layout == null || layout.IsOffline || layout.Parts.Count(p => !p.IsUnallocated) == 0)
                {
                    _log("Le nouveau disque n'est pas revenu en ligne : la copie est complète, mais l'agrandissement reste à faire dans Partitions. " + on.output.Trim());
                    return;
                }
                foreach (var m in plan.Moves.Where(x => x.Grows))
                {
                    var p = layout.Parts.FirstOrDefault(x => !x.IsUnallocated && x.Offset == m.To.Start * Sector);
                    if (p == null) continue;
                    var r = await PartitionService.Diskpart("select disk " + _dst, "select partition " + p.Number, "extend filesystem");
                    _log(r.code == 0 ? "Partition agrandie : " + Fmt.Size(m.From.Sectors * Sector) + " → " + Fmt.Size(m.To.Sectors * Sector) + "." : "Agrandissement à refaire dans Partitions : " + r.output.Trim());
                }
                FixRecovery(plan, layout);
            }
            finally
            {
                if (!newIds && keepSourceOnline)
                {
                    await PartitionService.Diskpart("select disk " + _dst, "offline disk noerr");
                    await PartitionService.Diskpart("select disk " + _src, "online disk noerr");
                }
            }
        }

        /// <summary>
        /// ReAgent.xml (environnement de récupération) note la position de sa partition sur le disque : si elle a bougé,
        /// on corrige, sinon « Réinitialiser ce PC » et les options de démarrage avancées ne marcheraient plus.
        /// </summary>
        void FixRecovery(ClonePlan plan, DiskLayout layout)
        {
            var moved = plan.Moves.Where(m => m.Shifted && m.From.IsRecovery).ToList();
            if (moved.Count == 0 || Main == null) return;
            try
            {
                var target = plan.Moves.First(m => m.From.Slot == Main.Entry.Slot).To.Start * Sector;
                var part = layout.Parts.FirstOrDefault(p => !p.IsUnallocated && p.Offset == target);
                if (!(part?.Wmi != null && Wmi.Raw(part.Wmi, "AccessPaths") is string[] paths)) return;
                var root = paths.FirstOrDefault(p => p.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase));
                var file = root + @"Windows\System32\Recovery\ReAgent.xml";
                if (root == null || !File.Exists(file)) return;
                var xml = File.ReadAllText(file);
                var fixedXml = xml;
                foreach (var m in moved)
                    fixedXml = Regex.Replace(fixedXml, "offset=\"" + (m.From.Start * Sector) + "\"", "offset=\"" + (m.To.Start * Sector) + "\"");
                if (fixedXml == xml) return;
                File.WriteAllText(file, fixedXml);
                _log("Emplacement de l'environnement de récupération corrigé.");
            }
            catch (Exception ex) { _log("Récupération Windows : emplacement non corrigé (" + ex.Message + "). Sur le PC, « reagentc /enable » la réactive."); }
        }
    }
}
