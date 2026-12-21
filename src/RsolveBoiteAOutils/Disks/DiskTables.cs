using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Rsolve.Disks
{
    /// <summary>
    /// Table de partitions d'un disque (GPT ou MBR), lue et réécrite octet par octet pour le clonage.
    /// Aucun accès au disque ici : tout est testé dans tests/Logique avec de fausses tables.
    /// </summary>
    public class DiskTable
    {
        public class Entry
        {
            public int Slot;             // place dans la table
            public long Start, End;      // secteurs, fin comprise
            public Guid Type, Id;        // GPT
            public ulong Attributes;     // GPT
            public byte[] NameBytes = new byte[72];
            public byte MbrType;         // MBR
            public bool Active;          // MBR
            public long Sectors => End - Start + 1;
            public string Name => Encoding.Unicode.GetString(NameBytes).TrimEnd('\0');
            public bool IsExtended => MbrType == 0x05 || MbrType == 0x0F;
            public bool IsRecovery => Type == RecoveryType || MbrType == 0x27;
            public Entry Copy() => (Entry)MemberwiseClone();
        }

        public static readonly Guid EfiType = new Guid("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
        public static readonly Guid MsrType = new Guid("e3c9e316-0b5c-4db8-817d-f92df00215ae");
        public static readonly Guid RecoveryType = new Guid("de94bba4-06d1-4d40-a16a-bfd50179d6ac");
        public static readonly Guid DataType = new Guid("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");

        public bool IsGpt;
        public int Sector = 512;
        public byte[] Mbr;               // premier secteur, tel quel
        public Guid DiskId;              // GPT
        public int Slots = 128, SlotSize = 128;
        public List<Entry> Entries = new List<Entry>();

        /// <summary>Lit la table. read(secteur, nombre) renvoie les octets demandés. Exception claire si la table est illisible.</summary>
        public static DiskTable Read(Func<long, int, byte[]> read, int sector, long diskSectors)
        {
            var t = new DiskTable { Sector = sector, Mbr = read(0, 1) };
            if (t.Mbr[510] != 0x55 || t.Mbr[511] != 0xAA) throw new InvalidOperationException("ce disque n'a pas de table de partitions (disque vierge ou effacé)");
            var types = Enumerable.Range(0, 4).Select(i => t.Mbr[446 + i * 16 + 4]).ToArray();
            if (types.Contains((byte)0xEE))
            {
                t.IsGpt = true;
                var entries = ReadGpt(t, read, 1) ? null : "principale";
                // Table principale abîmée : la copie de secours, au bout du disque, suffit
                if (entries != null && !ReadGpt(t, read, diskSectors - 1)) throw new InvalidOperationException("table de partitions GPT illisible (principale et secours)");
                return t;
            }
            for (int i = 0; i < 4; i++)
            {
                int o = 446 + i * 16;
                long start = BitConverter.ToUInt32(t.Mbr, o + 8), count = BitConverter.ToUInt32(t.Mbr, o + 12);
                if (t.Mbr[o + 4] == 0 || count == 0) continue;
                t.Entries.Add(new Entry { Slot = i, MbrType = t.Mbr[o + 4], Active = t.Mbr[o] == 0x80, Start = start, End = start + count - 1 });
            }
            return t;
        }

        static bool ReadGpt(DiskTable t, Func<long, int, byte[]> read, long lba)
        {
            var h = read(lba, 1);
            if (Encoding.ASCII.GetString(h, 0, 8) != "EFI PART") return false;
            int size = BitConverter.ToInt32(h, 12);
            if (size < 92 || size > t.Sector) return false;
            var copy = (byte[])h.Clone();
            Array.Clear(copy, 16, 4);
            if (Crc32(copy, 0, size) != BitConverter.ToUInt32(h, 16)) return false;
            int count = BitConverter.ToInt32(h, 80), slot = BitConverter.ToInt32(h, 84);
            if (count < 1 || count > 1024 || slot < 128 || slot > 1024) return false;
            var raw = read(BitConverter.ToInt64(h, 72), (count * slot + t.Sector - 1) / t.Sector);
            if (Crc32(raw, 0, count * slot) != BitConverter.ToUInt32(h, 88)) return false;
            t.DiskId = GuidAt(h, 56);
            t.Slots = count;
            t.SlotSize = slot;
            t.Entries.Clear();
            for (int i = 0; i < count; i++)
            {
                int o = i * slot;
                var type = GuidAt(raw, o);
                if (type == Guid.Empty) continue;
                var e = new Entry { Slot = i, Type = type, Id = GuidAt(raw, o + 16), Start = BitConverter.ToInt64(raw, o + 32), End = BitConverter.ToInt64(raw, o + 40), Attributes = BitConverter.ToUInt64(raw, o + 48) };
                Array.Copy(raw, o + 56, e.NameBytes, 0, 72);
                t.Entries.Add(e);
            }
            return true;
        }

        static Guid GuidAt(byte[] b, int o) { var g = new byte[16]; Array.Copy(b, o, g, 0, 16); return new Guid(g); }

        /// <summary>Secteurs occupés par le tableau des partitions GPT.</summary>
        public int TableSectors => (Slots * SlotSize + Sector - 1) / Sector;

        /// <summary>Dernier secteur utilisable par une partition sur un disque de cette taille.</summary>
        public long LastUsable(long diskSectors) => IsGpt ? diskSectors - 2 - TableSectors : Math.Min(diskSectors, 0xFFFFFFFFL) - 1;

        /// <summary>Morceaux à écrire sur un disque de « diskSectors » secteurs : (premier secteur, contenu).</summary>
        public List<(long lba, byte[] data)> Build(long diskSectors)
        {
            var list = new List<(long, byte[])>();
            var mbr = (byte[])Mbr.Clone();
            if (!IsGpt)
            {
                Array.Clear(mbr, 446, 64);
                foreach (var e in Entries)
                {
                    int o = 446 + e.Slot * 16;
                    // Partition inchangée : recopiée telle quelle (de vieux BIOS lisent encore les adresses CHS)
                    if (Mbr[o + 4] == e.MbrType && BitConverter.ToUInt32(Mbr, o + 8) == (uint)e.Start && BitConverter.ToUInt32(Mbr, o + 12) == (uint)e.Sectors)
                    { Array.Copy(Mbr, o, mbr, o, 16); continue; }
                    mbr[o] = e.Active ? (byte)0x80 : (byte)0;
                    // Adresses CHS : la valeur « au-delà » normalisée, plus personne ne s'en sert
                    mbr[o + 1] = 0xFE; mbr[o + 2] = 0xFF; mbr[o + 3] = 0xFF;
                    mbr[o + 4] = e.MbrType;
                    mbr[o + 5] = 0xFE; mbr[o + 6] = 0xFF; mbr[o + 7] = 0xFF;
                    BitConverter.GetBytes((uint)e.Start).CopyTo(mbr, o + 8);
                    BitConverter.GetBytes((uint)e.Sectors).CopyTo(mbr, o + 12);
                }
                list.Add((0, mbr));
                return list;
            }

            // MBR de protection : une seule partition 0xEE qui couvre tout
            Array.Clear(mbr, 446, 64);
            mbr[446 + 1] = 0x00; mbr[446 + 2] = 0x02; mbr[446 + 3] = 0x00;
            mbr[446 + 4] = 0xEE;
            mbr[446 + 5] = 0xFF; mbr[446 + 6] = 0xFF; mbr[446 + 7] = 0xFF;
            BitConverter.GetBytes(1u).CopyTo(mbr, 446 + 8);
            BitConverter.GetBytes((uint)Math.Min(diskSectors - 1, 0xFFFFFFFFL)).CopyTo(mbr, 446 + 12);
            mbr[510] = 0x55; mbr[511] = 0xAA;

            var table = new byte[TableSectors * Sector];
            foreach (var e in Entries)
            {
                int o = e.Slot * SlotSize;
                e.Type.ToByteArray().CopyTo(table, o);
                e.Id.ToByteArray().CopyTo(table, o + 16);
                BitConverter.GetBytes(e.Start).CopyTo(table, o + 32);
                BitConverter.GetBytes(e.End).CopyTo(table, o + 40);
                BitConverter.GetBytes(e.Attributes).CopyTo(table, o + 48);
                e.NameBytes.CopyTo(table, o + 56);
            }
            uint crc = Crc32(table, 0, Slots * SlotSize);
            byte[] Header(long self, long other, long tableAt)
            {
                var h = new byte[Sector];
                Encoding.ASCII.GetBytes("EFI PART").CopyTo(h, 0);
                BitConverter.GetBytes(0x00010000u).CopyTo(h, 8);
                BitConverter.GetBytes(92u).CopyTo(h, 12);
                BitConverter.GetBytes(self).CopyTo(h, 24);
                BitConverter.GetBytes(other).CopyTo(h, 32);
                BitConverter.GetBytes((long)2 + TableSectors).CopyTo(h, 40);
                BitConverter.GetBytes(LastUsable(diskSectors)).CopyTo(h, 48);
                DiskId.ToByteArray().CopyTo(h, 56);
                BitConverter.GetBytes(tableAt).CopyTo(h, 72);
                BitConverter.GetBytes((uint)Slots).CopyTo(h, 80);
                BitConverter.GetBytes((uint)SlotSize).CopyTo(h, 84);
                BitConverter.GetBytes(crc).CopyTo(h, 88);
                BitConverter.GetBytes(Crc32(h, 0, 92)).CopyTo(h, 16);
                return h;
            }
            long last = diskSectors - 1;
            // La copie de secours d'abord, le début du disque en dernier : interrompu avant la fin, le disque reste « vierge »
            list.Add((last - TableSectors, table));
            list.Add((last, Header(last, 1, last - TableSectors)));
            list.Add((2, table));
            list.Add((1, Header(1, last, 2)));
            list.Add((0, mbr));
            return list;
        }

        static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
        {
            uint c = (uint)i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();

        public static uint Crc32(byte[] b, int offset, int count)
        {
            uint c = 0xFFFFFFFF;
            for (int i = offset; i < offset + count; i++) c = CrcTable[(c ^ b[i]) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFF;
        }
    }

    /// <summary>
    /// Où va chaque partition sur le nouveau disque : à l'identique, resserrées pour un disque plus petit, ou avec la
    /// partition principale agrandie sur un disque plus grand (les partitions qui la suivent partent à la fin).
    /// </summary>
    public class ClonePlan
    {
        public class Move { public DiskTable.Entry From, To; public bool Grows => To.Sectors > From.Sectors; public bool Shifted => To.Start != From.Start; }

        public List<Move> Moves = new List<Move>();
        /// <summary>Pourquoi ce n'est pas possible (null si tout va bien).</summary>
        public string Problem;
        /// <summary>Octets qui manquent sur le disque de destination.</summary>
        public long MissingBytes;
        public bool Grows => Moves.Any(m => m.Grows);

        public static ClonePlan Make(DiskTable t, long destSectors, int mainSlot, bool grow)
        {
            var plan = new ClonePlan();
            long align = Math.Max(1, 1024 * 1024 / t.Sector);
            long last = t.LastUsable(destSectors);
            var list = t.Entries.OrderBy(e => e.Start).ToList();
            foreach (var e in list) plan.Moves.Add(new Move { From = e, To = e.Copy() });
            if (list.Count == 0) { plan.Problem = "Le disque source n'a aucune partition."; return plan; }

            if (list.Last().End > last)
            {
                // MBR : le démarrage « BIOS » dépend de la position des partitions, on ne les déplace pas
                if (!t.IsGpt)
                {
                    plan.MissingBytes = (list.Last().End - last) * t.Sector;
                    plan.Problem = "Les partitions vont plus loin que la fin du nouveau disque.";
                    return plan;
                }
                long end = 0;
                foreach (var m in plan.Moves)
                {
                    long at = Math.Min(m.From.Start, Up(end + 1, align));
                    if (end == 0) at = m.From.Start;
                    long size = m.From.Sectors;
                    m.To.Start = at;
                    m.To.End = at + size - 1;
                    end = m.To.End;
                }
                if (end > last)
                {
                    plan.MissingBytes = Up(end - last, align) * t.Sector;
                    plan.Problem = "Les partitions ne tiennent pas sur le nouveau disque.";
                    return plan;
                }
            }

            var main = plan.Moves.FindIndex(m => m.From.Slot == mainSlot);
            if (!grow || main < 0 || plan.Moves[main].From.IsExtended) return plan;
            if (!t.IsGpt && main != plan.Moves.Count - 1) return plan;
            // En partant de la fin : ce qui suit la partition principale est poussé au bout du disque
            long limit = last;
            var starts = new long[plan.Moves.Count];
            for (int i = plan.Moves.Count - 1; i > main; i--)
            {
                long at = Down(limit - plan.Moves[i].To.Sectors + 1, align);
                starts[i] = at;
                limit = at - 1;
            }
            long newEnd = Down(limit + 1, align) - 1;
            // Moins de 64 Mo à gagner : on ne déplace rien pour si peu
            if (newEnd - plan.Moves[main].To.End < 64 * align) return plan;
            plan.Moves[main].To.End = newEnd;
            for (int i = main + 1; i < plan.Moves.Count; i++)
            {
                long size = plan.Moves[i].To.Sectors;
                plan.Moves[i].To.Start = starts[i];
                plan.Moves[i].To.End = starts[i] + size - 1;
            }
            return plan;
        }

        static long Up(long v, long align) => (v + align - 1) / align * align;
        static long Down(long v, long align) => v / align * align;

        /// <summary>Table à écrire sur le nouveau disque. newIds : nouveaux identifiants (deux disques de données branchés ensemble).</summary>
        public DiskTable Result(DiskTable t, bool newIds, Func<Guid> newGuid)
        {
            var r = new DiskTable { IsGpt = t.IsGpt, Sector = t.Sector, Mbr = (byte[])t.Mbr.Clone(), DiskId = newIds ? newGuid() : t.DiskId, Slots = t.Slots, SlotSize = t.SlotSize };
            if (newIds && !t.IsGpt) Array.Copy(newGuid().ToByteArray(), 0, r.Mbr, 440, 4);   // signature du disque MBR
            foreach (var m in Moves)
            {
                var e = m.To.Copy();
                if (newIds && t.IsGpt) e.Id = newGuid();
                r.Entries.Add(e);
            }
            return r;
        }
    }

    /// <summary>Zones réellement utilisées d'une partition NTFS, d'après sa carte des blocs occupés.</summary>
    public static class UsedMap
    {
        /// <summary>
        /// bitmap : un bit par cluster. Les zones séparées par moins de « maxGap » octets sont réunies (une grosse lecture
        /// va plus vite que deux petites). La fin de la partition, hors clusters (copie du secteur de démarrage), est toujours prise.
        /// </summary>
        public static List<(long offset, long length)> Extents(byte[] bitmap, long clusters, int clusterSize, long partitionSize, long maxGap = 1024 * 1024)
        {
            var list = new List<(long, long)>();
            long start = -1, end = -1;
            void Take(long from, long to)
            {
                if (start < 0) { start = from; end = to; return; }
                if (from - end <= maxGap) { end = to; return; }
                list.Add((start, end - start));
                start = from; end = to;
            }
            long c = 0;
            while (c < clusters)
            {
                // Un octet entier libre ou occupé : on avance de huit clusters d'un coup
                if ((c & 7) == 0 && c + 8 <= clusters)
                {
                    var b = bitmap[c >> 3];
                    if (b == 0) { c += 8; continue; }
                    if (b == 0xFF) { Take(c * clusterSize, (c + 8) * clusterSize); c += 8; continue; }
                }
                if ((bitmap[c >> 3] >> (int)(c & 7) & 1) != 0) Take(c * clusterSize, (c + 1) * clusterSize);
                c++;
            }
            var tail = clusters * clusterSize;
            if (tail < partitionSize) Take(tail, partitionSize);
            if (start >= 0) list.Add((start, end - start));
            return list;
        }

        /// <summary>Lit la taille des clusters et leur nombre dans le premier secteur d'une partition NTFS. Null si ce n'est pas du NTFS lisible (BitLocker compris).</summary>
        public static (int clusterSize, long clusters)? Ntfs(byte[] boot)
        {
            if (boot == null || boot.Length < 512 || Encoding.ASCII.GetString(boot, 3, 8) != "NTFS    ") return null;
            int bps = BitConverter.ToUInt16(boot, 0x0B);
            int spc = boot[0x0D] <= 0x80 ? boot[0x0D] : 1 << (256 - boot[0x0D]);
            long total = BitConverter.ToInt64(boot, 0x28);
            if (bps < 512 || bps > 4096 || spc < 1 || total <= 0) return null;
            return (bps * spc, total / spc);
        }
    }
}
