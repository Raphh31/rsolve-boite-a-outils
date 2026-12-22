using System;
using System.Collections.Generic;
using System.Linq;

namespace Rsolve.Core
{
    /// <summary>Règles de lecture des plantages (sans accès à Windows : testées dans tests/Logique).</summary>
    public static class CrashRules
    {
        /// <summary>
        /// Un même plantage laisse plusieurs traces : « Kernel-Power 41 », « arrêt inattendu 6008 » et « BugCheck 1001 » au
        /// redémarrage suivant. On garde une ligne par plantage (l'écran bleu l'emporte sur l'arrêt brutal, un code connu sur
        /// un code absent). blue : écran bleu ; code : 0 si inconnu. Retourne les positions à garder.
        /// </summary>
        public static List<int> OnePerCrash(IList<(DateTime when, bool blue, long code)> events)
        {
            var window = TimeSpan.FromMinutes(10);
            var keep = new List<int>();
            foreach (var i in Enumerable.Range(0, events.Count).OrderByDescending(i => events[i].blue).ThenByDescending(i => events[i].code != 0).ThenBy(i => events[i].when))
            {
                var e = events[i];
                if (keep.Any(k => (events[k].when - e.when).Duration() <= window && (!e.blue || e.code == 0 || events[k].code == e.code))) continue;
                keep.Add(i);
            }
            return keep.OrderBy(i => i).ToList();
        }

        /// <summary>Code d'écran bleu dans un minidump : sa place dépend de Windows 32 ou 64 bits. 0 si illisible.</summary>
        public static long DumpCode(byte[] head)
        {
            if (head == null || head.Length < 0x40) return 0;
            var sig = System.Text.Encoding.ASCII.GetString(head, 0, 8);
            return sig == "PAGEDU64" ? BitConverter.ToUInt32(head, 0x38) : sig == "PAGEDUMP" ? BitConverter.ToUInt32(head, 0x28) : 0;
        }

        /// <summary>Pistes selon les codes d'écran bleu relevés.</summary>
        public static List<string> Leads(IEnumerable<long> codes, int gpuResets)
        {
            var c = new HashSet<long>(codes);
            var leads = new List<string>();
            bool Any(params long[] list) => list.Any(c.Contains);
            if (Any(0x124, 0x101, 0x9C)) leads.Add("Écran bleu matériel (WHEA) : retire tout overclocking, profil mémoire XMP / EXPO compris, vérifie les températures et l'alimentation, mets le BIOS à jour.");
            if (Any(0x7A, 0x77, 0x154, 0xEF, 0xF4, 0x24, 0x7B)) leads.Add("Écran bleu lié au stockage : sauvegarde les données, regarde la santé du disque (module Disques), son câble et son firmware.");
            if (gpuResets > 0 || Any(0x116, 0x117, 0xEA, 0x119)) leads.Add("Pilote graphique instable : réinstalle-le proprement (DDU puis pilote neuf) et vérifie la température de la carte graphique.");
            if (Any(0x1A, 0x50, 0x3B, 0xC2, 0x19, 0x109, 0x139, 0x1E0)) leads.Add("Codes typiques d'un problème de mémoire ou de pilote : lance le test de mémoire (module Système), barrette par barrette si besoin, et mets à jour les pilotes.");
            if (Any(0xD1, 0x0A, 0x9F, 0x133, 0x1E, 0x7E)) leads.Add("Codes typiques d'un pilote défaillant : mets à jour les pilotes (réseau, chipset, stockage) et le BIOS, ou reviens au pilote d'avant si ça a commencé après une mise à jour.");
            return leads;
        }
    }
}
