using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Rsolve.Core
{
    /// <summary>
    /// Les bibliothèques externes (LibreHardwareMonitor et ses dépendances) sont intégrées dans l'exe
    /// sous forme de ressources « lib.*.dll » et chargées directement depuis la mémoire au premier besoin.
    /// Aucun fichier n'est écrit sur le disque : personne ne peut glisser une fausse DLL que l'appli
    /// (lancée en administrateur) chargerait.
    /// </summary>
    public static class EmbeddedLibs
    {
        const string Prefix = "lib.";
        static readonly object Gate = new object();
        static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, string> _resources;

        public static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
        }

        /// <summary>Liste des DLL intégrées (diagnostic).</summary>
        public static string[] Names() => Map().Keys.OrderBy(k => k).ToArray();

        /// <summary>Nom d'assembly → nom de ressource, en gardant pour LibreHardwareMonitor la version du bon processeur.</summary>
        static Dictionary<string, string> Map()
        {
            if (_resources != null) return _resources;
            var rid = Rid();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in typeof(EmbeddedLibs).Assembly.GetManifestResourceNames())
            {
                if (!n.StartsWith(Prefix, StringComparison.Ordinal) || !n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                var file = n.Substring(Prefix.Length);
                if (file.StartsWith("win-", StringComparison.Ordinal))
                {
                    // « lib.win-x64.X.dll » : version propre à un processeur
                    var dot = file.IndexOf('.');
                    if (dot < 0 || file.Substring(0, dot) != rid) continue;
                    file = file.Substring(dot + 1);
                }
                map[Path.GetFileNameWithoutExtension(file)] = n;
            }
            return _resources = map;
        }

        static Assembly OnResolve(object sender, ResolveEventArgs args)
        {
            try
            {
                var name = new AssemblyName(args.Name).Name;
                if (name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)) return null;
                lock (Gate)
                {
                    if (Loaded.TryGetValue(name, out var done)) return done;

                    if (Map().TryGetValue(name, out var resource))
                    {
                        byte[] data;
                        using (var s = typeof(EmbeddedLibs).Assembly.GetManifestResourceStream(resource))
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            data = ms.ToArray();
                        }
                        var asm = Assembly.Load(data);
                        Loaded[name] = asm;
                        return asm;
                    }

                    // Assembly du framework demandée dans une autre version (ex. System.Management) : on rend celle déjà chargée
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                        if (string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase)) return a;
                    if (name == "System.Management") return typeof(System.Management.ManagementObject).Assembly;
                    return null;
                }
            }
            catch
            {
                return null;
            }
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
    }
}
