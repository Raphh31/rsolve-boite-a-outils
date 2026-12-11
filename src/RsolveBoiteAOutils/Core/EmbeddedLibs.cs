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
                    if (dir == null) return null;
                    var path = Path.Combine(dir, name + ".dll");
                    if (!File.Exists(path)) return null;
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

            // Un dossier par version de l'exe : deux versions différentes ne se marchent pas dessus
            var stamp = me.GetName().Version.ToString();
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
                        byte[] data;
                        using (var s = me.GetManifestResourceStream(n))
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            data = ms.ToArray();
                        }
                        var file = Path.Combine(root, n.Substring(Prefix.Length));
                        if (!SameContent(file, data)) File.WriteAllBytes(file, data);
                        if (!SameContent(file, data)) throw new IOException("Fichier modifié : " + file);
                    }
                    _dir = root;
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
