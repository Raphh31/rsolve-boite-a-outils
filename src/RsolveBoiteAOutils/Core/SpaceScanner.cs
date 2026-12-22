using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rsolve.Core
{
    /// <summary>
    /// « Ce qui prend de la place » : taille de chaque dossier d'un disque. Lecture seule, liens non suivis,
    /// fichiers OneDrive « en ligne uniquement » comptés pour zéro (ils ne prennent pas de place ici).
    /// </summary>
    public static class SpaceScanner
    {
        public class Node
        {
            public string Name = "";
            public Node Parent;
            public long Size;            // tout compris
            public long Files;           // nombre de fichiers, tout compris
            public bool Denied;          // dossier illisible (droits)
            public List<Node> Folders = new List<Node>();
            /// <summary>Gros fichiers posés directement dans ce dossier (les petits sont regroupés).</summary>
            public List<KeyValuePair<string, long>> BigFiles = new List<KeyValuePair<string, long>>();
            public long SmallFiles;      // taille cumulée des petits fichiers de ce dossier

            public string FullPath => Parent == null ? Name : Path.Combine(Parent.FullPath, Name);
        }

        public const long BigFile = 20L * 1024 * 1024;
        const FileAttributes OnlineOnly = (FileAttributes)0x400000 | FileAttributes.Offline;   // RECALL_ON_DATA_ACCESS

        /// <summary>Parcourt « C:\ » ou un dossier. progress : dossiers lus, octets comptés, dossier en cours.</summary>
        public static Node Scan(string root, Action<int, long, string> progress, CancellationToken ct)
        {
            var top = new Node { Name = root };
            var order = new List<Node>();
            var stack = new Stack<Node>();
            stack.Push(top);
            int folders = 0;
            long bytes = 0;
            var last = Environment.TickCount;
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var node = stack.Pop();
                order.Add(node);
                var path = node.FullPath;
                folders++;
                if (progress != null && unchecked(Environment.TickCount - last) > 150) { last = Environment.TickCount; progress(folders, bytes, path); }
                try
                {
                    foreach (var e in new DirectoryInfo(LongPath(path)).EnumerateFileSystemInfos())
                    {
                        FileAttributes a;
                        try { a = e.Attributes; } catch { continue; }
                        if ((a & FileAttributes.Directory) != 0)
                        {
                            if ((a & FileAttributes.ReparsePoint) != 0 && (a & (FileAttributes)0x400000) == 0 && !IsCloudFolder(a)) continue;   // jonction, lien
                            var child = new Node { Name = e.Name, Parent = node };
                            node.Folders.Add(child);
                            stack.Push(child);
                        }
                        else if (e is FileInfo f)
                        {
                            node.Files++;
                            if ((a & OnlineOnly) != 0) continue;
                            long len = 0;
                            try { len = f.Length; } catch { }
                            node.Size += len;
                            bytes += len;
                            if (len >= BigFile) node.BigFiles.Add(new KeyValuePair<string, long>(e.Name, len)); else node.SmallFiles += len;
                        }
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is System.Security.SecurityException) { node.Denied = true; }
            }
            // Les enfants sont toujours après leur parent dans « order » : on additionne en remontant
            for (int i = order.Count - 1; i > 0; i--)
            {
                order[i].Parent.Size += order[i].Size;
                order[i].Parent.Files += order[i].Files;
            }
            progress?.Invoke(folders, bytes, root);
            return top;
        }

        /// <summary>Les dossiers OneDrive portent une étiquette de lien (0x1000 à 0xF000 selon Windows) mais sont de vrais dossiers.</summary>
        static bool IsCloudFolder(FileAttributes a) => (a & (FileAttributes)0x80000) != 0 || (a & (FileAttributes)0x100000) != 0;   // PINNED / UNPINNED

        static string LongPath(string p) => Path.DirectorySeparatorChar == '\\' && p.Length > 2 && p[1] == ':' ? @"\\?\" + p : p;

        /// <summary>Plus gros fichiers de toute l'arborescence.</summary>
        public static List<KeyValuePair<string, long>> Biggest(Node root, int count)
        {
            var all = new List<KeyValuePair<Node, KeyValuePair<string, long>>>();
            var stack = new Stack<Node>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                foreach (var f in n.BigFiles) all.Add(new KeyValuePair<Node, KeyValuePair<string, long>>(n, f));
                foreach (var c in n.Folders) if (c.Size >= BigFile) stack.Push(c);
            }
            return all.OrderByDescending(x => x.Value.Value).Take(count)
                .Select(x => new KeyValuePair<string, long>(Path.Combine(x.Key.FullPath, x.Value.Key), x.Value.Value)).ToList();
        }

        /// <summary>Explication des gros éléments que les clients demandent toujours (et ceux qu'il ne faut pas supprimer à la main).</summary>
        public static string Explain(string name)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "pagefile.sys": return "Mémoire virtuelle de Windows : normal, ne pas supprimer";
                case "swapfile.sys": return "Fichier d'échange de Windows : normal";
                case "hiberfil.sys": return "Veille prolongée et démarrage rapide : « powercfg /h off » le retire";
                case "winsxs": return "Composants de Windows : « Nettoyage des composants Windows » plus haut, jamais à la main";
                case "installer": return "Installateurs gardés par Windows : ne pas supprimer (désinstallations impossibles ensuite)";
                case "windows.old": return "Ancien Windows : case plus haut";
                case "softwaredistribution": return "Mises à jour téléchargées : case « Cache de Windows Update »";
                case "system volume information": return "Points de restauration";
                case "$recycle.bin": return "Corbeille";
                case "memory.dmp": return "Copie de la mémoire au dernier écran bleu : supprimable";
                case "steamapps": return "Jeux Steam : à désinstaller depuis Steam";
                case "wpsystem":
                case "windowsapps": return "Applis du Store : à désinstaller depuis Logiciels";
                default: return "";
            }
        }
    }
}
