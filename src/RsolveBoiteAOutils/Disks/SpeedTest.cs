using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>Résultat d'un test de vitesse (une ligne façon CrystalDiskMark).</summary>
    public class SpeedLine
    {
        public string Name = "";
        public string Short = "";
        public double ReadMBps = double.NaN, WriteMBps = double.NaN;
        public double ReadIops, WriteIops;
        public double ReadLatencyUs, WriteLatencyUs;
    }

    /// <summary>
    /// Test de vitesse sur un fichier temporaire (rien d'autre n'est touché), sans cache Windows,
    /// pour mesurer le disque lui-même. Les tests reprennent ceux de CrystalDiskMark.
    /// </summary>
    public static class SpeedTest
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int toRead, out int read, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(SafeFileHandle h, IntPtr buffer, int toWrite, out int written, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFilePointerEx(SafeFileHandle h, long distance, out long newPos, uint method);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);

        const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        const uint CREATE_ALWAYS = 2, OPEN_EXISTING = 3;
        const uint FILE_FLAG_NO_BUFFERING = 0x20000000, FILE_FLAG_RANDOM_ACCESS = 0x10000000, FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
        const uint FILE_ATTRIBUTE_HIDDEN = 0x2, FILE_ATTRIBUTE_TEMPORARY = 0x100;

        public const string FileName = "RsolveTestVitesse.tmp";

        public static readonly (string name, string shortName, int block, int threads, bool random)[] Tests =
        {
            ("Séquentiel 1 Mo, 8 en parallèle", "SEQ1M Q8", 1 << 20, 8, false),
            ("Séquentiel 1 Mo, 1 à la fois", "SEQ1M Q1", 1 << 20, 1, false),
            ("Aléatoire 4 Ko, 32 en parallèle", "RND4K Q32", 4096, 32, true),
            ("Aléatoire 4 Ko, 1 à la fois", "RND4K Q1", 4096, 1, true),
        };

        public static string TestPath(string letter) => letter.TrimEnd('\\', ':') + @":\" + FileName;

        /// <summary>Lance tous les tests. progress(texte, avancement 0..1). Le fichier est toujours supprimé à la fin.</summary>
        public static List<SpeedLine> Run(string letter, long fileSize, int seconds, Action<string, double> progress, Action<SpeedLine> onLine, CancellationToken ct)
        {
            var path = TestPath(letter);
            var lines = Tests.Select(t => new SpeedLine { Name = t.name, Short = t.shortName }).ToList();
            try
            {
                Prepare(path, fileSize, progress, ct);
                int steps = Tests.Length * 2, step = 0;
                foreach (var write in new[] { false, true })
                {
                    for (int i = 0; i < Tests.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var t = Tests[i];
                        progress?.Invoke((write ? "Écriture" : "Lecture") + " : " + t.name, (double)step / steps);
                        Thread.Sleep(800); // laisse le disque se reposer entre deux tests
                        var (bytes, ios, sec) = Measure(path, fileSize, t.block, t.threads, t.random, write, seconds, ct);
                        var mbps = sec > 0 ? bytes / 1e6 / sec : 0;
                        var iops = sec > 0 ? ios / sec : 0;
                        var lat = ios > 0 ? sec * 1e6 / ios * t.threads : 0;
                        if (write) { lines[i].WriteMBps = mbps; lines[i].WriteIops = iops; lines[i].WriteLatencyUs = lat; }
                        else { lines[i].ReadMBps = mbps; lines[i].ReadIops = iops; lines[i].ReadLatencyUs = lat; }
                        onLine?.Invoke(lines[i]);
                        step++;
                    }
                }
                progress?.Invoke("Terminé", 1);
                return lines;
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }

        static IntPtr Alloc(int size)
        {
            var p = VirtualAlloc(IntPtr.Zero, (UIntPtr)size, 0x3000, 0x04);
            if (p == IntPtr.Zero) throw new OutOfMemoryException();
            return p;
        }

        static void Free(IntPtr p)
        {
            if (p != IntPtr.Zero) VirtualFree(p, UIntPtr.Zero, 0x8000);
        }

        static void FillRandom(IntPtr p, int size, int seed)
        {
            // Données aléatoires : les SSD qui compressent ne peuvent pas tricher
            var buf = new byte[size];
            new Random(seed).NextBytes(buf);
            Marshal.Copy(buf, 0, p, size);
        }

        static void Prepare(string path, long size, Action<string, double> progress, CancellationToken ct)
        {
            const int block = 1 << 20;
            using (var h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, CREATE_ALWAYS,
                       FILE_FLAG_NO_BUFFERING | FILE_FLAG_SEQUENTIAL_SCAN | FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_TEMPORARY, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "création du fichier de test impossible");
                var buf = Alloc(block);
                try
                {
                    FillRandom(buf, block, 42);
                    for (long done = 0; done < size; done += block)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!WriteFile(h, buf, block, out var w, IntPtr.Zero) || w != block)
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "écriture du fichier de test impossible");
                        if ((done / block) % 64 == 0) progress?.Invoke("Préparation du fichier de test (" + (done * 100 / size) + " %)", 0);
                    }
                }
                finally { Free(buf); }
            }
        }

        static (long bytes, long ios, double seconds) Measure(string path, long fileSize, int block, int threads, bool random, bool write, int seconds, CancellationToken ct)
        {
            long totalBytes = 0, totalIos = 0;
            string error = null;
            var start = new ManualResetEventSlim(false);
            var sw = new Stopwatch();
            var workers = new Thread[threads];
            long blocks = fileSize / block;
            long perThread = Math.Max(1, blocks / threads);

            for (int i = 0; i < threads; i++)
            {
                int index = i;
                workers[i] = new Thread(() =>
                {
                    IntPtr buf = IntPtr.Zero;
                    try
                    {
                        using (var h = CreateFile(path, write ? GENERIC_READ | GENERIC_WRITE : GENERIC_READ, 3, IntPtr.Zero, OPEN_EXISTING,
                                   FILE_FLAG_NO_BUFFERING | (random ? FILE_FLAG_RANDOM_ACCESS : FILE_FLAG_SEQUENTIAL_SCAN), IntPtr.Zero))
                        {
                            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                            buf = Alloc(block);
                            if (write) FillRandom(buf, block, 1000 + index);
                            var rnd = new Random(7919 * (index + 1));
                            long first = index * perThread % Math.Max(1, blocks), pos = 0;
                            long bytes = 0, ios = 0;
                            start.Wait();
                            while (sw.ElapsedMilliseconds < seconds * 1000L && !ct.IsCancellationRequested)
                            {
                                long blockIndex = random ? (long)(rnd.NextDouble() * blocks) : (first + pos) % blocks;
                                if (!random) pos = (pos + 1) % perThread;
                                if (!SetFilePointerEx(h, blockIndex * block, out _, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
                                int n;
                                bool ok = write ? WriteFile(h, buf, block, out n, IntPtr.Zero) : ReadFile(h, buf, block, out n, IntPtr.Zero);
                                if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
                                bytes += n;
                                ios++;
                            }
                            Interlocked.Add(ref totalBytes, bytes);
                            Interlocked.Add(ref totalIos, ios);
                        }
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }
                    finally
                    {
                        Free(buf);
                    }
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                workers[i].Start();
            }

            Thread.Sleep(150); // le temps que chaque fil ouvre son fichier
            sw.Start();
            start.Set();
            foreach (var w in workers) w.Join();
            sw.Stop();
            if (error != null && totalIos == 0) throw new IOException(error);
            return (totalBytes, totalIos, sw.Elapsed.TotalSeconds);
        }

        /// <summary>Avis en clair selon le type de disque.</summary>
        public static (HealthLevel level, string text) Verdict(DiskInfo d, List<SpeedLine> lines)
        {
            var seq = lines.Count > 0 ? lines[0].ReadMBps : double.NaN;
            if (double.IsNaN(seq)) return (HealthLevel.Unknown, "Test incomplet.");
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            var s = seq.ToString("0", fr) + " Mo/s en lecture séquentielle. ";
            var bus = d.Bus ?? "";
            if (bus.Equals("USB", StringComparison.OrdinalIgnoreCase) || d.IsRemovable)
            {
                if (seq < 45) return (HealthLevel.Caution, s + "C'est la vitesse de l'USB 2.0 : branche-le sur un port USB 3 (bleu ou marqué SS) avec un câble USB 3 si le support le permet.");
                return (HealthLevel.Good, s + "Normal pour un disque ou une clé en USB 3.");
            }
            if (d.IsNvme)
            {
                if (seq < 1000) return (HealthLevel.Caution, s + "Lent pour un SSD NVMe : vérifie qu'il est dans un emplacement M.2 relié au processeur (PCIe x4), qu'il ne chauffe pas (dissipateur) et qu'il n'est pas presque plein.");
                if (seq < 2500) return (HealthLevel.Good, s + "Vitesse typique d'un SSD NVMe PCIe 3.0, ou d'un PCIe 4.0 d'entrée de gamme.");
                return (HealthLevel.Good, s + "Très bonne vitesse, typique d'un SSD NVMe PCIe 4.0 ou plus.");
            }
            if (d.IsSsd)
            {
                if (seq < 300) return (HealthLevel.Caution, s + "Lent pour un SSD SATA (450 à 560 Mo/s attendus) : vérifie le mode AHCI dans le BIOS, le câble SATA et le port (SATA 3 / 6 Gb/s). Un SSD presque plein ralentit aussi.");
                if (seq < 450) return (HealthLevel.Good, s + "Correct pour un SSD SATA, un peu en dessous du maximum de l'interface.");
                return (HealthLevel.Good, s + "Vitesse maximale de l'interface SATA : parfait.");
            }
            if (d.IsHdd)
            {
                var rnd = lines.Count > 3 ? lines[3].ReadIops : 0;
                if (seq < 60) return (HealthLevel.Caution, s + "Lent même pour un disque dur : disque ancien, en fin de vie ou très sollicité. Un passage sur SSD changerait la vie du PC.");
                return (HealthLevel.Good, s + "Normal pour un disque dur. Les accès aléatoires (" + rnd.ToString("0", fr) + " opérations/s) restent la grosse faiblesse des disques durs : un SSD est 50 à 100 fois plus rapide là-dessus.");
            }
            return (HealthLevel.Unknown, s);
        }
    }
}
