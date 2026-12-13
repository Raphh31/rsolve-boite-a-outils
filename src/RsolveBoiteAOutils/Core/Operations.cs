using System;
using System.Collections.Generic;
using System.Linq;

namespace Rsolve.Core
{
    /// <summary>
    /// Opérations longues en cours (clonage, formatage, DISM, sauvegarde, réparations…).
    /// La fenêtre principale s'en sert pour prévenir avant de se fermer : quitter au milieu d'un clonage
    /// ou d'une restauration d'image laisse un disque inutilisable.
    /// </summary>
    public static class Operations
    {
        static readonly List<string> Running = new List<string>();

        /// <summary>À utiliser avec using : l'opération est retirée de la liste à la fin, même en cas d'erreur.</summary>
        public static IDisposable Begin(string name)
        {
            lock (Running) Running.Add(name);
            return new Token(name);
        }

        /// <summary>Noms des opérations en cours (vide s'il n'y en a pas).</summary>
        public static string[] Current()
        {
            lock (Running) return Running.Distinct().ToArray();
        }

        sealed class Token : IDisposable
        {
            string _name;
            public Token(string name) { _name = name; }

            public void Dispose()
            {
                if (_name == null) return;
                lock (Running) Running.Remove(_name);
                _name = null;
            }
        }
    }
}
