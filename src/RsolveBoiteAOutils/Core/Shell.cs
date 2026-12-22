using System.Diagnostics;

namespace Rsolve.Core
{
    /// <summary>Lancer un programme : avec les droits normaux de l'utilisateur, ou avec ceux de l'appli (administrateur).</summary>
    public static class Shell
    {
        /// <summary>Page web, fichier ou dossier (voir DesktopShell). Vrai si l'ouverture est passée par le Bureau, sans les droits administrateur.</summary>
        public static bool OpenAsUser(string target, string args = null)
        {
            if (!Env.IsWinPE && RsolvePilotes.Infra.DesktopShell.Open(target, args)) return true;
            Start(target, args);
            return false;
        }

        /// <summary>Outil Windows qui a besoin des droits administrateur (gestionnaire de périphériques, test mémoire…).</summary>
        public static void Start(string target, string args = null)
        {
            try
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = true };
                if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
                using (Process.Start(psi)) { }
            }
            catch { }
        }
    }
}
