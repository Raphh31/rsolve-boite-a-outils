using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Rsolve.Core
{
    /// <summary>
    /// Opérations longues en cours (clonage, formatage, DISM, sauvegarde, réparations…).
    /// La fenêtre principale s'en sert pour prévenir avant de se fermer : quitter au milieu d'un clonage
    /// ou d'une restauration d'image laisse un disque inutilisable. Tant qu'une opération tourne, le PC ne se met
    /// pas en veille tout seul (un portable qui s'endort au milieu d'un clonage, c'est pareil).
    /// </summary>
    public static class Operations
    {
        sealed class Item { public string Name; public string Screen; }

        static readonly List<Item> Running = new List<Item>();

        /// <summary>Titre de l'écran affiché (renseigné par la fenêtre principale) : pour y revenir d'un clic.</summary>
        public static Func<string> CurrentScreen;

        /// <summary>Une opération vient de commencer ou de finir (peut arriver sur n'importe quel fil).</summary>
        public static event Action Changed;

        /// <summary>À utiliser avec using : l'opération est retirée de la liste à la fin, même en cas d'erreur.</summary>
        public static IDisposable Begin(string name)
        {
            string screen = null;
            try { screen = CurrentScreen?.Invoke(); } catch { }
            var item = new Item { Name = name, Screen = screen };
            lock (Running)
            {
                Running.Add(item);
                if (Running.Count == 1) StayAwake.Set(true);
            }
            Notify();
            return new Token(item);
        }

        /// <summary>Noms des opérations en cours (vide s'il n'y en a pas).</summary>
        public static string[] Current()
        {
            lock (Running) return Running.Select(r => r.Name).Distinct().ToArray();
        }

        /// <summary>Écran d'où la dernière opération a été lancée.</summary>
        public static string Screen()
        {
            lock (Running) return Running.LastOrDefault()?.Screen;
        }

        static void Notify() { try { Changed?.Invoke(); } catch { } }

        sealed class Token : IDisposable
        {
            Item _item;
            public Token(Item item) { _item = item; }

            public void Dispose()
            {
                var i = System.Threading.Interlocked.Exchange(ref _item, null);
                if (i == null) return;
                lock (Running)
                {
                    Running.Remove(i);
                    if (Running.Count == 0) StayAwake.Set(false);
                }
                Notify();
            }
        }

        /// <summary>Demande à Windows de ne pas se mettre en veille (visible dans « powercfg /requests »).</summary>
        static class StayAwake
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct ReasonContext { public uint Version; public uint Flags; [MarshalAs(UnmanagedType.LPWStr)] public string Reason; }

            [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr PowerCreateRequest(ref ReasonContext context);
            [DllImport("kernel32.dll", SetLastError = true)] static extern bool PowerSetRequest(IntPtr request, int type);
            [DllImport("kernel32.dll", SetLastError = true)] static extern bool PowerClearRequest(IntPtr request, int type);

            const int SystemRequired = 1;
            static IntPtr _request;

            public static void Set(bool on)
            {
                try
                {
                    if (_request == IntPtr.Zero)
                    {
                        if (!on) return;
                        var c = new ReasonContext { Version = 0, Flags = 1, Reason = "Rsolve Boîte à outils : opération en cours" };
                        _request = PowerCreateRequest(ref c);
                        if (_request == new IntPtr(-1)) { _request = IntPtr.Zero; return; }
                    }
                    if (on) PowerSetRequest(_request, SystemRequired); else PowerClearRequest(_request, SystemRequired);
                }
                catch { }
            }
        }
    }
}
