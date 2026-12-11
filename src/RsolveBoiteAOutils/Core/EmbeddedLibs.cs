using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

namespace Rsolve.Core
{
    /// <summary>
    /// Les bibliothèques externes (LibreHardwareMonitor et ses dépendances) sont intégrées dans l'exe
    /// sous forme de ressources « lib.*.dll ». Au premier besoin, elles sont extraites dans un même dossier
    /// puis chargées depuis là (les dépendances entre elles se retrouvent toutes seules).
    /// Chaque fichier extrait est comparé octet par octet à la version intégrée avant d'être chargé :
    /// une DLL déposée là par quelqu'un d'autre est écrasée, jamais chargée.
    /// </summary>
    public static class EmbeddedLibs
    {
        const string Prefix = "lib.";
        static readonly object Gate = new object();
        static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        static string _dir;
        static bool _failed;

        public static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
        }

        /// <summary>Liste des DLL intégrées (pour l'écran « À propos » et le diagnostic).</summary>
        public static string[] Names()
            => typeof(EmbeddedLibs).Assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
                .Select(n => n.Substring(Prefix.Length)).ToArray();

        static Assembly OnResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                var name = new AssemblyName(args.Name).Name;
                if (name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)) return null;
                lock (Gate)
                {
                    if (Loaded.TryGetValue(name, out var done)) return done;
                    var dir = Extract();
                    var path = dir == null ? null : Path.Combine(dir, name + ".dll");
                    if (path == null || !File.Exists(path))
                    {
                        // Assembly du framework demandée dans une autre version (ex. System.Management) :
                        // on rend celle qui est déjà chargée
                        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                            if (string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase)) return a;
                        if (name == "System.Management") return typeof(System.Management.ManagementObject).Assembly;
                        return null;
                    }
                    var asm = Assembly.LoadFrom(path);
                    Loaded[name] = asm;
                    return asm;
                }
            }
            catch
            {
                return null;
            }
        }

        static string Extract()
        {
            if (_dir != null || _failed) return _dir;
            var me = typeof(EmbeddedLibs).Assembly;
            var names = me.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();
            if (names.Length == 0) { _failed = true; return null; }

            // Un dossier par version de l'exe et par architecture : deux versions ne se marchent pas dessus
            var rid = Rid();
            var stamp = me.GetName().Version + "-" + rid;
            var roots = new List<string>();
            try { roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Rsolve", "lib", stamp)); } catch { }
            try { roots.Add(Path.Combine(Path.GetTempPath(), "Rsolve", "lib", stamp)); } catch { }

            foreach (var root in roots)
            {
                try
                {
                    Directory.CreateDirectory(root);
                    foreach (var n in names)
                    {
                        // « lib.win-x64.X.dll » : version propre à un processeur, extraite seulement pour le bon
                        var fileName = n.Substring(Prefix.Length);
                        if (fileName.StartsWith("win-", StringComparison.Ordinal))
                        {
                            var dot = fileName.IndexOf('.');
                            if (dot < 0 || fileName.Substring(0, dot) != rid) continue;
                            fileName = fileName.Substring(dot + 1);
                        }
                        byte[] data;
                        using (var s = me.GetManifestResourceStream(n))
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            data = ms.ToArray();
                        }
                        var file = Path.Combine(root, fileName);
                        if (!SameContent(file, data)) File.WriteAllBytes(file, data);
                        if (!SameContent(file, data)) throw new IOException("Fichier modifié : " + file);
                    }
                    _dir = root;
                    CleanOld(root);
                    return root;
                }
                catch
                {
                    // Dossier en lecture seule ou fichier verrouillé par une autre version : on tente le suivant
                }
            }
            _failed = true;
            return null;
        }

        /// <summary>Supprime les dossiers laissés par les anciennes versions (ceux encore utilisés sont ignorés).</summary>
        static void CleanOld(string current)
        {
            try
            {
                var parent = Path.GetDirectoryName(current);
                foreach (var dir in Directory.GetDirectories(parent))
                {
                    if (string.Equals(dir, current, StringComparison.OrdinalIgnoreCase)) continue;
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            catch { }
        }

        /// <summary>Architecture du processus : win-x64, win-x86 ou win-arm64.</summary>
        public static string Rid()
        {
            try
            {
                switch (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture)
                {
                    case System.Runtime.InteropServices.Architecture.Arm64: return "win-arm64";
                    case System.Runtime.InteropServices.Architecture.X86: return "win-x86";
                    case System.Runtime.InteropServices.Architecture.X64: return "win-x64";
                }
            }
            catch { }
            return Environment.Is64BitProcess ? "win-x64" : "win-x86";
        }

        static bool SameContent(string file, byte[] data)
        {
            try
            {
                if (!File.Exists(file)) return false;
                var info = new FileInfo(file);
                if (info.Length != data.Length) return false;
                using (var sha = SHA256.Create())
                using (var f = File.OpenRead(file))
                {
                    var a = sha.ComputeHash(f);
                    var b = sha.ComputeHash(data);
                    return a.SequenceEqual(b);
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
