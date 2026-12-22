using System.Collections.Generic;
using System.Linq;

namespace Rsolve.Core
{
    /// <summary>
    /// Ce que la recherche (Ctrl+K) connaît : une phrase simple, l'écran, la carte, et les mots qu'on taperait.
    /// L'auto-test vérifie que chaque écran et chaque carte existent vraiment.
    /// </summary>
    public static class ActionIndex
    {
        public sealed class Entry
        {
            public string Label, Module, Card, Words;
            /// <summary>Vrai : seulement dans WinPE ; faux : seulement sous Windows ; null : partout.</summary>
            public bool? WinPE;
            public Entry(string label, string module, string card, string words, bool? winpe = null) { Label = label; Module = module; Card = card; Words = words; WinPE = winpe; }
        }

        public static readonly List<Entry> All = new List<Entry>
        {
            new Entry("Lancer le bilan du PC", "Bilan", null, "diagnostic etat controle verifier"),
            new Entry("Rapport d'intervention", "Bilan", "Rapport d'intervention", "client compte rendu pdf imprimer"),
            new Entry("PC lent", "Scénarios", null, "rame ralentissement lenteur performance"),
            new Entry("PC neuf à préparer", "Scénarios", null, "nouveau installation configuration"),
            new Entry("Avant réinstallation", "Scénarios", null, "formater reinstaller windows"),
            new Entry("Santé des disques (SMART)", "Disques", null, "ssd hdd nvme usure etat hard disk sentinel crystaldiskinfo"),
            new Entry("Test de surface d'un disque", "Disques", null, "secteurs defectueux bad blocks lecture"),
            new Entry("Test de vitesse d'un disque", "Disques", null, "crystaldiskmark debit benchmark lenteur"),
            new Entry("Températures et charge", "Performances", null, "chauffe capteurs ventilateur cpu gpu hwinfo afterburner"),
            new Entry("Benchmark et overlay en jeu", "Performances", null, "fps jeu rtss images par seconde presentmon"),
            new Entry("Écrans bleus et plantages", "Plantages", null, "bsod crash erreur redemarre tout seul fige whea"),
            new Entry("Infos du PC", "Système", "Ce PC", "modele processeur carte mere bios numero serie ram"),
            new Entry("Clé Windows et activation", "Système", "Licence Windows", "licence produit activer"),
            new Entry("État de la batterie", "Système", "Batterie", "autonomie portable usure"),
            new Entry("Tester la mémoire (RAM)", "Système", "Test de la mémoire (RAM)", "barrette memtest", false),
            new Entry("Diagnostic réseau", "Réseau", null, "internet wifi connexion ping dns lent coupure"),
            new Entry("Mots de passe Wi-Fi enregistrés", "Réseau", null, "cle wifi"),
            new Entry("Créer un point de restauration", "Réparations", "Créer un point de restauration", "retour arriere", false),
            new Entry("Réparer les fichiers de Windows (DISM + SFC)", "Réparations", "Réparer les fichiers de Windows", "corrompu sfc dism scannow image", false),
            new Entry("Windows Update bloqué", "Réparations", "Réinitialiser Windows Update", "mise a jour echoue boucle erreur", false),
            new Entry("Plus d'internet : réinitialiser le réseau", "Réparations", "Réinitialiser le réseau", "winsock tcp ip dns", false),
            new Entry("Imprimante bloquée", "Réparations", "Imprimante bloquée", "impression spouleur file attente", false),
            new Entry("Analyse antivirus (Defender)", "Réparations", "Analyse antivirus (Microsoft Defender)", "virus malware infecte", false),
            new Entry("Petits soucis de Windows (heure, Store, recherche…)", "Réparations", "Petits soucis de Windows", "horloge menu demarrer explorateur barre des taches icones", false),
            new Entry("Réparer le démarrage de Windows", "Réparations", "Réparer le démarrage de Windows", "boot bcd bcdboot uefi mbr ne demarre plus", true),
            new Entry("Annuler une mise à jour qui bloque le démarrage", "Réparations", "Annuler une mise à jour qui bloque le démarrage", "boucle redemarrage update", true),
            new Entry("Vérifier les fichiers de Windows hors ligne (SFC)", "Réparations", "Vérifier les fichiers système hors ligne", "corrompu sfc scannow", true),
            new Entry("Réparer le système de fichiers (chkdsk)", "Réparations", "Réparer le système de fichiers du disque", "chkdsk erreurs disque ntfs", true),
            new Entry("Un PC ne démarre plus : clé de secours", "Clé WinPE", null, "windows boot demarrage bcd ecran noir secours", false),
            new Entry("Pilotes à mettre à jour", "Pilotes", null, "driver drivers mise a jour manquant"),
            new Entry("Revenir à un pilote précédent", "Pilotes", "Revenir à une version précédente", "driver rollback ancien"),
            new Entry("Sauvegarder les pilotes", "Pilotes", "Sauvegardes de pilotes", "driver export"),
            new Entry("Plus de son", "Périphérique disparu", null, "audio haut parleur casque micro"),
            new Entry("Wi-Fi, Bluetooth ou webcam disparus", "Périphérique disparu", null, "peripherique absent camera"),
            new Entry("Libérer de la place", "Nettoyage", null, "nettoyer temporaire cache disque plein windows.old corbeille"),
            new Entry("Ce qui prend de la place", "Nettoyage", "Ce qui prend de la place", "gros dossiers fichiers taille espace treesize"),
            new Entry("Programmes au démarrage", "Démarrage", null, "lancement automatique lent boot"),
            new Entry("Désinstaller un logiciel", "Logiciels", null, "supprimer programme enlever"),
            new Entry("Installer les logiciels courants", "Logiciels", "Installer et mettre à jour (winget)", "chrome firefox vlc 7zip adobe winget"),
            new Entry("Retirer les applis préinstallées", "Logiciels", "Applis préinstallées inutiles", "bloatware candy crush"),
            new Entry("Sauvegarder les données d'un client", "Sauvegarde", null, "copier documents photos disque externe"),
            new Entry("Restaurer une sauvegarde", "Sauvegarde", "Restaurer une sauvegarde", "remettre fichiers"),
            new Entry("Cloner un disque", "Image et clonage", "Cloner un disque entier", "copier ssd remplacer migrer"),
            new Entry("Image d'une partition (WIM)", "Image et clonage", "Capturer une partition dans un fichier image", "wim capture"),
            new Entry("Partitions : agrandir, réduire, formater", "Partitions", null, "diskpart easeus lettre gpt mbr formater"),
            new Entry("Créer la clé WinPE", "Clé WinPE", "Créer la clé WinPE", "usb secours boot iso ventoy"),
            new Entry("BitLocker : état et déverrouillage", "Clé WinPE", "BitLocker", "chiffrement cle recuperation", false),
            new Entry("Déverrouiller un disque BitLocker", "Outils WinPE", "BitLocker", "chiffrement cle recuperation", true),
            new Entry("Outils de secours", "Outils WinPE", null, "invite commandes registre redemarrer"),
            new Entry("Ranger et partir (fin d'intervention)", "Fin d'intervention", null, "terminer retirer outils rapport final"),
            new Entry("Protéger les fiches clients", "Fin d'intervention", "Tes fiches clients", "bitlocker cle chiffrer dossier"),
        };

        /// <summary>Tous les mots tapés doivent se retrouver (début de mot, sans accents ni majuscules). Les meilleurs d'abord.</summary>
        public static List<Entry> Find(string query)
        {
            var words = LogRules.Fold(query).Split(new[] { ' ', '-', '\'' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return new List<Entry>();
            return All.Select(e => new { e, score = Score(e, words) }).Where(x => x.score > 0).OrderByDescending(x => x.score).Select(x => x.e).ToList();
        }

        static int Score(Entry e, string[] words)
        {
            var label = Tokens(e.Label);
            var other = Tokens(e.Words + " " + e.Module + " " + (e.Card ?? ""));
            int total = 0;
            foreach (var w in words)
            {
                if (label.Any(t => t == w)) total += 6;
                else if (label.Any(t => t.StartsWith(w))) total += 5;
                else if (other.Any(t => t == w)) total += 4;
                else if (other.Any(t => t.StartsWith(w))) total += 3;
                else if (w.Length >= 4 && label.Concat(other).Any(t => t.Contains(w))) total += 1;
                else return 0;
            }
            return total;
        }

        static string[] Tokens(string s) => LogRules.Fold(s).Replace("wi-fi", "wifi wi-fi").Split(new[] { ' ', '-', '\'', '(', ')', ',', ':', '+', '…', '/' }, System.StringSplitOptions.RemoveEmptyEntries);
    }
}
