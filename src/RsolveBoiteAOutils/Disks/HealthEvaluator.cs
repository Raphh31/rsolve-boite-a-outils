using System;
using System.Linq;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>
    /// Transforme les valeurs SMART en un score de santé lisible (0 à 100 %) et en conseils.
    /// Principe : partir de 100 % et retirer des points pour chaque signe d'usure ou de casse,
    /// avec un plafond quand un seuil fabricant est franchi.
    /// </summary>
    public static class HealthEvaluator
    {
        public static void Evaluate(DiskInfo d)
        {
            d.Problems.Clear();
            d.Advice.Clear();

            if (!d.HasSmart && !d.LifeLeft.HasValue)
            {
                d.Level = HealthLevel.Unknown;
                d.Health = 0;
                if (d.WindowsHealth == "Défaillant")
                {
                    d.Level = HealthLevel.Bad;
                    d.Problems.Add("Windows signale ce disque comme défaillant.");
                }
                else if (d.WindowsHealth == "Avertissement")
                {
                    d.Level = HealthLevel.Caution;
                    d.Problems.Add("Windows signale un avertissement sur ce disque.");
                }
                d.Advice.Add(string.IsNullOrEmpty(d.SmartError)
                    ? "Les données de santé ne sont pas accessibles pour ce disque."
                    : "Données de santé inaccessibles : " + d.SmartError + ".");
                return;
            }

            double score = 100;
            double cap = 100;

            if (d.IsNvme && d.Nvme != null) EvaluateNvme(d, ref score, ref cap);
            else EvaluateAta(d, ref score, ref cap);

            // Usure SSD : normale, prévue par le fabricant. Elle se voit dans le pourcentage mais n'est un problème qu'à la fin
            // (un SSD à 84 % de vie restante va très bien : pas question d'inquiéter le client).
            double wear = 100;
            if (d.IsSsd && d.LifeLeft.HasValue)
            {
                wear = d.LifeLeft.Value;
                if (d.LifeLeft <= 10) d.Problems.Add("SSD presque usé : " + d.LifeLeft + " % de durée de vie restante.");
                else if (d.LifeLeft <= 30) d.Problems.Add("SSD bien entamé : " + d.LifeLeft + " % de durée de vie restante.");
            }

            // Température
            if (d.TemperatureC.HasValue)
            {
                int limit = d.IsNvme ? 70 : d.IsSsd ? 65 : 55;
                if (d.TemperatureC >= limit + 10) { score -= 10; d.Problems.Add("Température très élevée : " + d.TemperatureC + " °C."); }
                else if (d.TemperatureC >= limit) { score -= 3; d.Problems.Add("Température élevée : " + d.TemperatureC + " °C."); }
            }

            if (d.WindowsHealth == "Défaillant") { cap = Math.Min(cap, 10); d.Problems.Add("Windows signale aussi ce disque comme défaillant."); }

            var faults = Math.Max(0, Math.Min(score, cap));
            d.Health = (int)Math.Round(Math.Max(0, Math.Min(faults, wear)));
            d.Level = faults >= 95 ? HealthLevel.Good : faults >= 50 ? HealthLevel.Caution : HealthLevel.Bad;
            if (wear <= 10) d.Level = HealthLevel.Bad;
            else if (wear <= 30 && d.Level == HealthLevel.Good) d.Level = HealthLevel.Caution;

            // Conseils
            switch (d.Level)
            {
                case HealthLevel.Good:
                    d.Advice.Add("Rien à signaler. Garde quand même une sauvegarde de tes données importantes.");
                    break;
                case HealthLevel.Caution:
                    d.Advice.Add(faults >= 95 ? "Le SSD fonctionne bien mais approche de sa fin de vie prévue : garde une sauvegarde à jour et prévois son remplacement."
                        : "Fais une sauvegarde des données dès maintenant et surveille ce disque régulièrement.");
                    if (d.IsHdd) d.Advice.Add("Si les secteurs réalloués ou en attente augmentent, prévois son remplacement.");
                    break;
                case HealthLevel.Bad:
                    d.Advice.Add("Sauvegarde les données en priorité, puis remplace ce disque.");
                    d.Advice.Add("Évite les longues opérations d'écriture (défragmentation, gros transferts) tant que les données ne sont pas copiées.");
                    break;
            }
            if (d.CrcErrors > 0 && !d.IsRemovable)
                d.Advice.Add("Des erreurs CRC sont apparues : change le câble SATA ou le port, ce n'est généralement pas le disque.");
        }

        static void EvaluateNvme(DiskInfo d, ref double score, ref double cap)
        {
            var n = d.Nvme;
            if ((n.CriticalWarning & 0x01) != 0) { cap = Math.Min(cap, 30); d.Problems.Add("Réserve de blocs sous le seuil critique."); }
            if ((n.CriticalWarning & 0x02) != 0) { score -= 10; d.Problems.Add("Le SSD a signalé une surchauffe."); }
            if ((n.CriticalWarning & 0x04) != 0) { cap = Math.Min(cap, 10); d.Problems.Add("Fiabilité dégradée signalée par le SSD lui-même."); }
            if ((n.CriticalWarning & 0x08) != 0) { cap = Math.Min(cap, 5); d.Problems.Add("Le SSD est passé en lecture seule."); }
            if ((n.CriticalWarning & 0x10) != 0) { score -= 20; d.Problems.Add("Panne de la mémoire de secours (cache)."); }

            if (n.SpareThreshold > 0 && n.AvailableSpare < n.SpareThreshold + 10)
            {
                score -= 20;
                d.Problems.Add("Réserve de blocs basse : " + n.AvailableSpare + " % (seuil " + n.SpareThreshold + " %).");
            }

            if (n.MediaErrors > 0)
            {
                score -= Math.Min(40, 5 + (double)n.MediaErrors * 2);
                d.Problems.Add(Fmt.Num((long)n.MediaErrors) + " erreur(s) d'intégrité des données.");
            }
            if (n.CriticalTempMinutes > 0) d.Problems.Add("A déjà passé " + Fmt.Num(n.CriticalTempMinutes) + " min en température critique.");
        }

        static void EvaluateAta(DiskInfo d, ref double score, ref double cap)
        {
            if (d.Attributes == null) return;

            // Seuil fabricant franchi sur un attribut important : panne annoncée par le disque
            foreach (var a in d.Attributes.Where(x => x.BelowThreshold))
            {
                var important = a.IsCritical || (a.Threshold >= 5 && (a.Id == 0x01 || a.Id == 0x03 || a.Id == 0x07 || a.Id == 0xE7 || a.Id == 0xE9 || a.Id == 0xB1));
                if (important)
                {
                    cap = Math.Min(cap, 10);
                    d.Problems.Add("Seuil d'alerte du fabricant dépassé : " + a.Name + ".");
                }
            }

            if (d.Reallocated > 0)
            {
                score -= Math.Min(50, 3 + d.Reallocated.Value * 0.5);
                d.Problems.Add(Fmt.Num(d.Reallocated.Value) + " secteur(s) réalloué(s) : des zones abîmées ont été remplacées par la réserve.");
            }
            if (d.Pending > 0)
            {
                score -= Math.Min(50, 5 + d.Pending.Value * 2);
                d.Problems.Add(Fmt.Num(d.Pending.Value) + " secteur(s) instable(s) en attente : risque de perte de données.");
            }
            if (d.Uncorrectable > 0)
            {
                score -= Math.Min(50, 5 + d.Uncorrectable.Value * 2);
                d.Problems.Add(Fmt.Num(d.Uncorrectable.Value) + " erreur(s) de lecture non corrigible(s).");
            }

            if (d.Attributes.FirstOrDefault(x => x.Id == 0x0A) is SmartAttribute spin && spin.Raw > 0 && d.IsHdd)
            {
                score -= 15;
                d.Problems.Add("Le moteur a eu du mal à démarrer (" + Fmt.Num(spin.Raw) + " tentatives).");
            }
            if (d.CrcErrors > 50) d.Problems.Add(Fmt.Num(d.CrcErrors.Value) + " erreurs de transfert (câble ou port).");
        }
    }
}
