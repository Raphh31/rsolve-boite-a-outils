using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Rsolve.Core;
using RsolvePilotes.Infra;

namespace Rsolve.Perf
{
    /// <summary>Vérification de la signature numérique (Authenticode) d'un exe téléchargé.</summary>
    public static class Signature
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class WinTrustFileInfo
        {
            public uint cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo));
            public string pcwszFilePath;
            public IntPtr hFile = IntPtr.Zero;
            public IntPtr pgKnownSubject = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        class WinTrustData
        {
            public uint cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustData));
            public IntPtr pPolicyCallbackData = IntPtr.Zero;
            public IntPtr pSIPClientData = IntPtr.Zero;
            public uint dwUIChoice = 2;          // WTD_UI_NONE
            public uint fdwRevocationChecks = 0; // WTD_REVOKE_NONE (marche aussi hors ligne)
            public uint dwUnionChoice = 1;       // WTD_CHOICE_FILE
            public IntPtr pFile;
            public uint dwStateAction = 0;       // WTD_STATEACTION_IGNORE
            public IntPtr hWVTStateData = IntPtr.Zero;
            public IntPtr pwszURLReference = IntPtr.Zero;
            public uint dwProvFlags = 0;
            public uint dwUIContext = 0;
            public IntPtr pSignatureSettings = IntPtr.Zero;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, [In] WinTrustData data);

        static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        /// <summary>Vrai si le fichier porte une signature valide reconnue par Windows.</summary>
        public static bool IsValid(string path)
        {
            var info = new WinTrustFileInfo { pcwszFilePath = path };
            var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
            try
            {
                Marshal.StructureToPtr(info, pInfo, false);
                var data = new WinTrustData { pFile = pInfo };
                return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, data) == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.DestroyStructure(pInfo, typeof(WinTrustFileInfo));
                Marshal.FreeHGlobal(pInfo);
            }
        }

        /// <summary>Nom de l'éditeur qui a signé (CN du certificat), ou "" si non signé.</summary>
        public static string Signer(string path)
        {
            try
            {
                var cert = X509Certificate.CreateFromSignedFile(path);
                var m = Regex.Match(cert.Subject ?? "", @"CN=(""[^""]+""|[^,]+)");
                return m.Success ? m.Groups[1].Value.Trim('"') : cert.Subject;
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>Téléchargements des outils tiers, rangés dans le dossier Outils à côté de l'exe (réutilisés de PC en PC).</summary>
    public static class ToolBox
    {
        static string _dir;

        /// <summary>Dossier Outils (calculé une fois : la recherche d'un dossier inscriptible écrit un fichier test).</summary>
        public static string Dir => _dir ?? (_dir = Env.DataDir("Outils"));

        public static void Download(string url, string dest)
        {
            Http.Init();
            var tmp = dest + ".part";
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "RsolveBoiteAOutils/1.0 (+https://github.com/Raphh31)";
                wc.DownloadFile(url, tmp);
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
        }
    }

    /// <summary>
    /// PawnIO : petit pilote signé et open source qui remplace WinRing0 (signalé par Windows Defender).
    /// Il donne accès aux températures du processeur et aux sondes de la carte mère.
    /// </summary>
    public static class PawnIO
    {
        public const string SetupUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe";
        public const string Site = "https://pawnio.eu/";

        public static Version InstalledVersion()
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var k = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"))
                    {
                        if (Version.TryParse(k?.GetValue("DisplayVersion") as string, out var v)) return v;
                    }
                }
                catch { }
            }
            return null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        /// <summary>Vrai si le pilote répond (installé et démarré).</summary>
        public static bool DeviceReady()
        {
            try
            {
                using (var h = CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
                    return !h.IsInvalid;
            }
            catch { return false; }
        }

        /// <summary>LibreHardwareMonitor 0.9.6 demande PawnIO 2.0 minimum.</summary>
        public static bool UpToDate => InstalledVersion() is Version v && v >= new Version(2, 0, 0, 0);

        /// <summary>Télécharge l'installeur officiel, vérifie sa signature, puis l'installe sans fenêtre.</summary>
        public static string Install(Action<string> log)
        {
            var file = Path.Combine(Path.GetTempPath(), "PawnIO_setup_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
            try
            {
                log?.Invoke("Téléchargement de PawnIO depuis le dépôt officiel…");
                ToolBox.Download(SetupUrl, file);
                if (!Signature.IsValid(file))
                    return "L'installeur téléchargé n'a pas de signature valide : installation annulée par sécurité. Installe-le à la main depuis " + Site;
                log?.Invoke("Signature vérifiée (" + Signature.Signer(file) + "). Installation…");
                var p = Process.Start(new ProcessStartInfo(file, "-install -silent") { UseShellExecute = false, CreateNoWindow = true });
                p.WaitForExit(180000);
                if (!p.HasExited) return "L'installation de PawnIO ne répond plus.";
                var v = InstalledVersion();
                if (v == null) return "PawnIO ne s'est pas installé (code " + p.ExitCode + ").";
                log?.Invoke("PawnIO " + v + " installé.");
                return null;
            }
            catch (Exception ex)
            {
                return "Installation de PawnIO impossible : " + ex.Message;
            }
            finally
            {
                try { if (File.Exists(file)) File.Delete(file); } catch { }
            }
        }
    }
}
