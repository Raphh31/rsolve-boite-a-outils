using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

namespace Rsolve.Core
{
    /// <summary>
    /// Photo instantanée d'un disque (cliché VSS de Windows) : on copie la photo au lieu du disque, donc aussi les fichiers
    /// ouverts (Outlook, navigateur, compta en cours). Retirée à la fin. Si Windows refuse, on copie simplement le disque.
    /// </summary>
    public sealed class Snapshot : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateSymbolicLink(string link, string target, int flags);

        string _id, _dir, _root, _link;

        /// <summary>Crée la photo de « C:\ ». Null si ce n'est pas possible (WinPE, disque sans protection, service arrêté).</summary>
        public static Snapshot TryCreate(string root, out string why)
        {
            why = null;
            if (Env.IsWinPE) { why = "WinPE"; return null; }
            var s = new Snapshot { _root = root };
            try
            {
                using (var cls = new ManagementClass(@"root\cimv2", "Win32_ShadowCopy", null))
                using (var p = cls.GetMethodParameters("Create"))
                {
                    p["Volume"] = root;
                    p["Context"] = "ClientAccessible";
                    using (var r = cls.InvokeMethod("Create", p, null))
                    {
                        var code = Convert.ToInt32(r["ReturnValue"]);
                        if (code != 0) { why = "code " + code; return null; }
                        s._id = r["ShadowID"] as string;
                    }
                }
                var device = Wmi.Str(Wmi.Query("SELECT DeviceObject FROM Win32_ShadowCopy WHERE ID='" + s._id + "'").FirstOrDefault(), "DeviceObject");
                if (device.Length == 0) { why = "photo introuvable"; s.Dispose(); return null; }
                s._dir = RsolvePilotes.Infra.SecureTemp.NewDirectory("rsolve-photo");
                s._link = Path.Combine(s._dir, "disque");
                if (!CreateSymbolicLink(s._link, device.TrimEnd('\\') + "\\", 1) || !Directory.Exists(s._link)) { why = "accès à la photo refusé"; s.Dispose(); return null; }
                return s;
            }
            catch (Exception ex) { why = ex.Message; s.Dispose(); return null; }
        }

        /// <summary>Chemin dans la photo d'un dossier du disque (inchangé s'il est sur un autre disque).</summary>
        public string Map(string path)
            => path.StartsWith(_root, StringComparison.OrdinalIgnoreCase) ? Path.Combine(_link, path.Substring(_root.Length)) : path;

        public void Dispose()
        {
            // Le lien d'abord (jamais son contenu), puis la photo
            try { if (_link != null && Directory.Exists(_link)) Directory.Delete(_link, false); } catch { }
            try { if (_dir != null) Directory.Delete(_dir, false); } catch { }
            if (_id != null)
                try { foreach (ManagementObject o in Wmi.Query("SELECT * FROM Win32_ShadowCopy WHERE ID='" + _id + "'")) o.Delete(); } catch { }
            _id = _dir = _link = null;
        }
    }
}
