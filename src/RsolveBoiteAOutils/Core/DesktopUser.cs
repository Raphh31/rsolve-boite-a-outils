using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using Microsoft.Win32;

namespace Rsolve.Core
{
    /// <summary>
    /// Utilisateur assis devant le PC. Chez un client dont le compte n'est pas administrateur, l'appli tourne sous un
    /// AUTRE compte (celui du mot de passe administrateur tapé) : son dossier temporaire, son « Démarrage » et ses
    /// logiciels ne sont pas ceux du client. On retrouve le vrai utilisateur par le propriétaire de l'Explorateur.
    /// </summary>
    public static class DesktopUser
    {
        static readonly Lazy<(string sid, string profile)> Found = new Lazy<(string, string)>(Detect);

        /// <summary>Identifiant du compte du client (celui de l'appli si on ne trouve pas mieux).</summary>
        public static string Sid => Found.Value.sid;

        /// <summary>Vrai si l'appli tourne sous un autre compte que celui du client.</summary>
        public static bool IsOther
        {
            get { try { return !Env.IsWinPE && Sid != WindowsIdentity.GetCurrent().User?.Value; } catch { return false; } }
        }

        public static string Profile => Found.Value.profile;
        public static string Local => Path.Combine(Profile, "AppData", "Local");
        public static string Roaming => Path.Combine(Profile, "AppData", "Roaming");
        public static string Temp => IsOther ? Path.Combine(Local, "Temp") : Path.GetTempPath();
        public static string Name => Path.GetFileName(Profile.TrimEnd('\\'));

        /// <summary>Registre du client (équivalent de HKCU). À fermer avec using.</summary>
        public static RegistryKey OpenRegistry(string subKey, bool write = false)
            => IsOther ? Registry.Users.OpenSubKey(Sid + "\\" + subKey, write) : Registry.CurrentUser.OpenSubKey(subKey, write);

        public static RegistryKey CreateRegistry(string subKey)
            => IsOther ? Registry.Users.CreateSubKey(Sid + "\\" + subKey) : Registry.CurrentUser.CreateSubKey(subKey);

        static (string, string) Detect()
        {
            var sid = "";
            try
            {
                int session;
                using (var me = Process.GetCurrentProcess()) session = me.SessionId;
                foreach (ManagementObject p in Wmi.Query("SELECT * FROM Win32_Process WHERE Name='explorer.exe' AND SessionId=" + session))
                {
                    var r = p.InvokeMethod("GetOwnerSid", null, null);
                    sid = r?["Sid"] as string ?? "";
                    if (sid.StartsWith("S-1-5-21-") || sid.StartsWith("S-1-12-1-")) break;
                }
            }
            catch { }
            var mine = "";
            try { mine = WindowsIdentity.GetCurrent().User?.Value ?? ""; } catch { }
            var myProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (sid.Length == 0 || sid == mine) return (mine, myProfile);
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid))
                {
                    var dir = Environment.ExpandEnvironmentVariables(k?.GetValue("ProfileImagePath") as string ?? "");
                    if (dir.Length > 3 && Directory.Exists(dir)) return (sid, dir);
                }
            }
            catch { }
            return (mine, myProfile);
        }
    }
}
