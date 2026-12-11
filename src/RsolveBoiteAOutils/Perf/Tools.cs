using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Rsolve.Core;
using RsolvePilotes.Infra;

namespace Rsolve.Perf
{
    /// <summary>Téléchargements des outils tiers, rangés dans le dossier Outils à côté de l'exe (réutilisés de PC en PC).</summary>
    public static class ToolBox
    {
        static string _dir;

        /// <summary>Dossier Outils (calculé une fois : la recherche d'un dossier inscriptible écrit un fichier test).</summary>
        public static string Dir => _dir ?? (_dir = Env.DataDir("Outils"));

        public static void Download(string url, string dest)
        {
            // Uniquement en HTTPS : un téléchargement en clair pourrait être modifié en route
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("adresse non sécurisée refusée : " + url);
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
            // Dossier protégé : personne ne peut remplacer l'installeur entre la vérification et le lancement
            var dir = SecureTemp.NewDirectory("rsolve-pawnio");
            var file = Path.Combine(dir, "PawnIO_setup.exe");
            try
            {
                log?.Invoke("Téléchargement de PawnIO depuis le dépôt officiel…");
                ToolBox.Download(SetupUrl, file);
                // Le fichier reste ouvert en lecture seule partagée : impossible de le modifier jusqu'au lancement
                using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!Authenticode.IsValid(file))
                        return "L'installeur téléchargé n'a pas de signature valide : installation annulée par sécurité. Installe-le à la main depuis " + Site;
                    log?.Invoke("Signature vérifiée (" + Authenticode.Signer(file) + "). Installation…");
                    var p = Process.Start(new ProcessStartInfo(file, "-install -silent") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir });
                    p.WaitForExit(180000);
                    if (!p.HasExited) return "L'installation de PawnIO ne répond plus.";
                    var v = InstalledVersion();
                    if (v == null) return "PawnIO ne s'est pas installé (code " + p.ExitCode + ").";
                    log?.Invoke("PawnIO " + v + " installé.");
                    return null;
                }
            }
            catch (Exception ex)
            {
                return "Installation de PawnIO impossible : " + ex.Message;
            }
            finally
            {
                SecureTemp.Delete(dir);
            }
        }
    }
}
