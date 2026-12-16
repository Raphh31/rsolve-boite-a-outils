using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Rsolve.Core
{
    /// <summary>
    /// Mises à jour de Windows (sécurité, cumulatives, .NET, Defender…) par l'API officielle de Windows Update,
    /// comme le bouton « Rechercher des mises à jour ». Les mises à niveau de version (24H2 vers 25H2…)
    /// et les mises à jour facultatives sont laissées de côté : trop longues pour un scénario, à faire à part.
    /// </summary>
    public static class WindowsUpdates
    {
        public class Result
        {
            public int Found, Installed, Failed;
            public bool Reboot;
            public string Error;
            public List<string> Titles = new List<string>();
        }

        public static Result InstallAll(Action<string> log)
        {
            var r = new Result();
            try
            {
                dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session"));
                session.ClientApplicationID = "Rsolve Boite a outils";
                dynamic searcher = session.CreateUpdateSearcher();
                searcher.Online = true;
                log?.Invoke("Recherche des mises à jour Windows (une à deux minutes)…");
                dynamic found = searcher.Search("IsInstalled=0 and Type='Software' and IsHidden=0 and BrowseOnly=0");
                dynamic coll = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl"));
                foreach (dynamic u in found.Updates)
                {
                    string title = Try(() => (string)u.Title, "?");
                    if (IsUpgrade(u)) { log?.Invoke("Laissée de côté (nouvelle version de Windows, à installer à part) : " + title); continue; }
                    if (!Try(() => (bool)u.EulaAccepted, true)) u.AcceptEula();
                    coll.Add(u);
                    r.Titles.Add(title);
                }
                r.Found = r.Titles.Count;
                if (r.Found == 0) { log?.Invoke("Aucune mise à jour à installer."); return r; }
                foreach (var t in r.Titles) log?.Invoke("  • " + t);

                log?.Invoke("Téléchargement de " + r.Found + " mise(s) à jour…");
                dynamic downloader = session.CreateUpdateDownloader();
                downloader.Updates = coll;
                downloader.Download();

                log?.Invoke("Installation (peut prendre longtemps, ne pas éteindre le PC)…");
                dynamic installer = session.CreateUpdateInstaller();
                installer.Updates = coll;
                dynamic res = installer.Install();
                r.Reboot = Try(() => (bool)res.RebootRequired, false);
                int count = coll.Count;
                for (int i = 0; i < count; i++)
                {
                    // 2 = réussi, 3 = réussi avec erreurs, 4 = échec, 5 = annulé
                    int code = Try(() => (int)res.GetUpdateResult(i).ResultCode, 4);
                    if (code == 2 || code == 3) r.Installed++; else r.Failed++;
                }
            }
            catch (COMException ex) { r.Error = RsolvePilotes.Services.WindowsUpdateService.Explain(ex); }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        /// <summary>Mise à niveau de version de Windows (catégorie « Upgrades ») : à ne pas installer dans un scénario.</summary>
        static bool IsUpgrade(dynamic u)
        {
            try
            {
                foreach (dynamic c in u.Categories)
                {
                    string name = c.Name;
                    if (string.Equals(name, "Upgrades", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { }
            return false;
        }

        static T Try<T>(Func<T> f, T fallback)
        {
            try { return f(); } catch { return fallback; }
        }
    }
}
