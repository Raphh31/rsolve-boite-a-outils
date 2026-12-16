using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Rsolve.Perf
{
    /// <summary>
    /// Affichage dans les jeux via RivaTuner Statistics Server (RTSS), comme le fait HWiNFO :
    /// on écrit notre texte dans la mémoire partagée de RTSS et c'est RTSS qui le dessine dans le jeu.
    /// Rien n'est injecté par Rsolve : pas de risque avec les anti-triche.
    /// Protocole repris du SDK officiel de RTSS (RTSSSharedMemorySample, fonction UpdateOSD).
    /// </summary>
    public static unsafe class RtssOsd
    {
        const string MapName = "RTSSSharedMemoryV2";
        const string OwnerName = "Rsolve";
        const uint FILE_MAP_ALL_ACCESS = 0xF001F;
        const uint Signature = 0x52545353; // 'RTSS'

        // En-tête RTSS_SHARED_MEMORY (DWORD = 4 octets)
        const int OffVersion = 4, OffOsdEntrySize = 20, OffOsdArrOffset = 24, OffOsdArrSize = 28, OffOsdFrame = 32, OffBusy = 36;
        // RTSS_SHARED_MEMORY_OSD_ENTRY : szOSD[256], szOSDOwner[256], szOSDEx[4096]
        const int OffOwner = 256, OffTextEx = 512, SizeText = 256, SizeTextEx = 4096;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr OpenFileMapping(uint access, bool inherit, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr MapViewOfFile(IntPtr h, uint access, uint offHigh, uint offLow, UIntPtr bytes);

        [DllImport("kernel32.dll")]
        static extern bool UnmapViewOfFile(IntPtr p);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        static readonly Encoding Ansi = Encoding.GetEncoding(1252);
        static readonly byte[] Owner = Encoding.ASCII.GetBytes(OwnerName);

        /// <summary>Vrai si RTSS tourne et que sa mémoire partagée est prête.</summary>
        public static bool IsRunning => Version() >= 0x00020000;

        /// <summary>Version de la mémoire partagée (0 si RTSS ne tourne pas).</summary>
        public static uint Version()
        {
            uint v = 0;
            With((p, size) =>
            {
                if (*(uint*)p == Signature) v = *(uint*)(p + OffVersion);
                return true;
            });
            return v;
        }

        /// <summary>Les balises de mise en forme (couleurs, tailles) existent depuis la v2.11.</summary>
        public static bool SupportsTags => Version() >= 0x0002000B;

        /// <summary>Écrit le texte dans notre emplacement (le prend s'il n'en a pas encore).</summary>
        public static bool Update(string text)
        {
            var data = Ansi.GetBytes(text ?? "");
            return With((p, size) =>
            {
                if (*(uint*)p != Signature) return false;
                uint version = *(uint*)(p + OffVersion);
                if (version < 0x00020000) return false;
                uint entrySize = *(uint*)(p + OffOsdEntrySize);
                uint arrOffset = *(uint*)(p + OffOsdArrOffset);
                uint arrSize = *(uint*)(p + OffOsdArrSize);
                if (entrySize < OffTextEx || arrSize == 0 || !Fits(size, arrOffset, arrSize, entrySize)) return false;

                // 1er passage : notre emplacement déjà pris ; 2e : le premier libre.
                // L'emplacement 0 reste réservé aux clients principaux (MSI Afterburner…), comme dans le SDK.
                for (int pass = 0; pass < 2; pass++)
                {
                    for (uint e = 1; e < arrSize; e++)
                    {
                        byte* entry = p + arrOffset + e * entrySize;
                        byte* owner = entry + OffOwner;
                        if (pass == 1 && owner[0] == 0) Copy(owner, Owner, SizeText);
                        if (!Equal(owner, Owner)) continue;

                        bool extended = version >= 0x00020007 && entrySize >= OffTextEx + SizeTextEx;
                        byte* dst = extended ? entry + OffTextEx : entry;
                        int cap = extended ? SizeTextEx : SizeText;

                        if (version >= 0x0002000E)
                        {
                            // Verrou de RTSS (bit 0) : si le rendu est en train de lire, on saute cette mise à jour
                            int* busy = (int*)(p + OffBusy);
                            if (!TryLock(busy)) return true;
                            try { Copy(dst, data, cap); }
                            finally { Interlocked.Exchange(ref *busy, 0); }
                        }
                        else
                        {
                            Copy(dst, data, cap);
                        }
                        Interlocked.Increment(ref *(int*)(p + OffOsdFrame));
                        return true;
                    }
                }
                return false; // tous les emplacements sont pris
            });
        }

        /// <summary>Libère notre emplacement (le texte disparaît du jeu).</summary>
        public static void Release()
        {
            With((p, size) =>
            {
                if (*(uint*)p != Signature || *(uint*)(p + OffVersion) < 0x00020000) return false;
                uint entrySize = *(uint*)(p + OffOsdEntrySize);
                uint arrOffset = *(uint*)(p + OffOsdArrOffset);
                uint arrSize = *(uint*)(p + OffOsdArrSize);
                if (entrySize < OffTextEx || !Fits(size, arrOffset, arrSize, entrySize)) return false;
                for (uint e = 1; e < arrSize; e++)
                {
                    byte* entry = p + arrOffset + e * entrySize;
                    if (!Equal(entry + OffOwner, Owner)) continue;
                    for (uint i = 0; i < entrySize; i++) entry[i] = 0;
                    Interlocked.Increment(ref *(int*)(p + OffOsdFrame));
                }
                return true;
            });
        }

        static bool TryLock(int* busy)
        {
            for (int i = 0; i < 4; i++)
            {
                int old = *busy;
                if ((old & 1) == 0 && Interlocked.CompareExchange(ref *busy, old | 1, old) == old) return true;
                Thread.SpinWait(50);
            }
            return false;
        }

        static void Copy(byte* dst, byte[] src, int capacity)
        {
            int n = Math.Min(src.Length, capacity - 1);
            for (int i = 0; i < n; i++) dst[i] = src[i];
            dst[n] = 0;
        }

        static bool Equal(byte* s, byte[] value)
        {
            for (int i = 0; i < value.Length; i++)
                if (s[i] != value[i]) return false;
            return s[value.Length] == 0;
        }

        static bool With(PtrFunc body)
        {
            var h = OpenFileMapping(FILE_MAP_ALL_ACCESS, false, MapName);
            if (h == IntPtr.Zero) return false;
            try
            {
                var view = MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, UIntPtr.Zero);
                if (view == IntPtr.Zero) return false;
                long size = 0;
                if (VirtualQuery(view, out var mbi, (UIntPtr)Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION))) != UIntPtr.Zero)
                    size = mbi.RegionSize.ToInt64();
                if (size < 64) return false;
                try { return body((byte*)view, size); }
                finally { UnmapViewOfFile(view); }
            }
            catch
            {
                return false;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        delegate bool PtrFunc(byte* p, long size);

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll")]
        static extern UIntPtr VirtualQuery(IntPtr address, out MEMORY_BASIC_INFORMATION info, UIntPtr length);

        /// <summary>
        /// Vérifie que le tableau des emplacements annoncé par RTSS tient bien dans la mémoire partagée :
        /// on n'écrit jamais en dehors, même si la mémoire de RTSS était abîmée ou d'une version inconnue.
        /// </summary>
        static bool Fits(long size, uint arrOffset, uint arrSize, uint entrySize)
            => size > 0 && arrSize < 4096 && entrySize < 16 * 1024 * 1024 && (long)arrOffset + (long)arrSize * entrySize <= size;
    }

    /// <summary>Trouver, lancer et installer RTSS.</summary>
    public static class RtssApp
    {
        public const string WingetId = "Guru3D.RTSS";
        public const string OfficialPage = "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download";

        public static string FindExe()
        {
            foreach (var dir in Candidates())
            {
                try
                {
                    if (string.IsNullOrEmpty(dir)) continue;
                    var exe = Path.Combine(dir, "RTSS.exe");
                    if (File.Exists(exe)) return exe;
                }
                catch { }
            }
            return null;
        }

        static System.Collections.Generic.IEnumerable<string> Candidates()
        {
            // Programmes installés (les deux vues du registre)
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                string found = null;
                try
                {
                    using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var un = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (un != null)
                            foreach (var name in un.GetSubKeyNames())
                            {
                                using (var k = un.OpenSubKey(name))
                                {
                                    var dn = k?.GetValue("DisplayName") as string ?? "";
                                    if (dn.IndexOf("RivaTuner Statistics Server", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    var loc = k.GetValue("InstallLocation") as string;
                                    if (string.IsNullOrEmpty(loc))
                                    {
                                        var un2 = (k.GetValue("UninstallString") as string ?? "").Trim('"');
                                        if (un2.Length > 0) loc = Path.GetDirectoryName(un2);
                                    }
                                    found = loc;
                                    break;
                                }
                            }
                    }
                }
                catch { }
                if (found != null) yield return found;
            }
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            yield return Path.Combine(pf86, "RivaTuner Statistics Server");
            yield return Path.Combine(pf, "RivaTuner Statistics Server");
        }

        public static bool ProcessRunning
        {
            get
            {
                var list = Process.GetProcessesByName("RTSS");
                foreach (var p in list) p.Dispose();
                return list.Length > 0;
            }
        }

        /// <summary>
        /// Désinstalle RTSS (installé par la boîte à outils) : fermeture, puis winget, puis son propre
        /// désinstalleur en secours. Retourne null si c'est fait, sinon le message à afficher.
        /// </summary>
        public static string Uninstall(Action<string> log)
        {
            try { RtssOsd.Release(); } catch { }
            foreach (var name in new[] { "RTSS", "RTSSHooksLoader64", "RTSSHooksLoader", "EncoderServer64", "EncoderServer" })
                foreach (var p in Process.GetProcessesByName(name))
                    using (p) { try { p.Kill(); p.WaitForExit(5000); } catch { } }

            log?.Invoke("Désinstallation de RTSS avec winget…");
            Rsolve.Core.Runner.Capture(Rsolve.Core.Runner.Sys("cmd.exe"),
                "/c winget uninstall --id " + WingetId + " -e --silent --accept-source-agreements --disable-interactivity", 600000);
            if (FindExe() == null) { Rsolve.Core.Footprint.Forget(Rsolve.Core.Footprint.Rtss); return null; }

            // Secours : le désinstalleur de RTSS (NSIS, option /S), seulement s'il est dans Program Files
            string command = null;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var un = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                        foreach (var sub in un?.GetSubKeyNames() ?? new string[0])
                            using (var k = un.OpenSubKey(sub))
                                if ((k?.GetValue("DisplayName") as string ?? "").IndexOf("RivaTuner Statistics Server", StringComparison.OrdinalIgnoreCase) >= 0)
                                    command = command ?? k.GetValue("UninstallString") as string;
                }
                catch { }
            }
            var exe = Rsolve.Core.ClientRules.ExeOfCommand(command);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            bool InDir(string d) => exe != null && !string.IsNullOrEmpty(d) && Path.GetFullPath(exe).StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
            if (exe == null || !File.Exists(exe) || !(InDir(pf) || InDir(pf86)))
                return "RTSS n'a pas pu être désinstallé automatiquement : à retirer depuis Paramètres > Applications.";
            log?.Invoke("Désinstalleur de RTSS…");
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(exe, "/S") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) }))
                    p.WaitForExit(180000);
                // L'outil de désinstallation NSIS se relance en copie temporaire : on laisse quelques secondes
                for (int i = 0; i < 60 && FindExe() != null; i++) Thread.Sleep(500);
            }
            catch (Exception ex) { return "désinstallation de RTSS impossible : " + ex.Message; }
            if (FindExe() != null) return "RTSS est toujours présent : à retirer depuis Paramètres > Applications.";
            Rsolve.Core.Footprint.Forget(Rsolve.Core.Footprint.Rtss);
            return null;
        }

        /// <summary>Lance RTSS (il se range dans la zone de notification) et attend sa mémoire partagée.</summary>
        public static bool Start()
        {
            var exe = FindExe();
            if (exe == null) return false;
            try
            {
                if (!ProcessRunning)
                    Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
                for (int i = 0; i < 40; i++)
                {
                    if (RtssOsd.IsRunning) return true;
                    Thread.Sleep(250);
                }
            }
            catch { }
            return RtssOsd.IsRunning;
        }
    }
}
