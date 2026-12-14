// Format3DS - Fat32.cs: cálculo de geometría FAT32 (según Microsoft fatgen103 y la especificación
// de sistema de archivos de la SD Association) y generación de las estructuras en disco.

using System;
using System.Collections.Generic;
using System.Text;

namespace Format3DS
{
    /// <summary>Geometría imposible. Retryable = probar un clúster menor podría resolverlo.</summary>
    internal sealed class GeometryException : InvalidOperationException
    {
        public readonly bool Retryable;
        public GeometryException(string message, bool retryable) : base(message) { Retryable = retryable; }
    }

    internal sealed class Fat32Layout
    {
        public const uint MinClusters = 65525;          // por debajo, cualquier driver lo trataría como FAT16
        public const uint MaxClusters = 0x0FFFFFF5;     // valores superiores están reservados
        public const uint ClusterMargin = 16;           // margen recomendado por Microsoft junto a los límites
        public const int MinReservedSectors = 32;       // valor estándar de Windows para FAT32
        public const int NumFats = 2;

        public int BytesPerSector;
        public long PartitionStartLba;      // también "sectores ocultos" en el BPB
        public uint TotalSectors;           // sectores de la partición
        public int SectorsPerCluster;
        public int ReservedSectors;
        public uint FatSectors;             // sectores por cada copia de la FAT
        public uint ClusterCount;
        public long AlignmentBytes;

        public int ClusterBytes { get { return SectorsPerCluster * BytesPerSector; } }
        public long FatStartLba { get { return ReservedSectors; } }                         // relativo a la partición
        public long DataStartLba { get { return ReservedSectors + (long)NumFats * FatSectors; } } // relativo
        public long PartitionOffsetBytes { get { return PartitionStartLba * BytesPerSector; } }
        public long DataOffsetBytes { get { return (PartitionStartLba + DataStartLba) * BytesPerSector; } }
        public long UsableBytes { get { return (long)ClusterCount * ClusterBytes; } }
        public bool DataAligned { get { return AlignmentBytes > 0 && DataOffsetBytes % AlignmentBytes == 0; } }

        /// <summary>
        /// Calcula la geometría. El área de datos (clúster 2) queda alineada a alignBytes en el disco,
        /// igual que hace el SD Formatter oficial: mejor rendimiento y menos desgaste de la flash.
        /// Lanza InvalidOperationException si el tamaño de clúster no es válido para este volumen.
        /// </summary>
        public static Fat32Layout Compute(int bytesPerSector, long startLba, long totalSectors, int clusterBytes,
            long alignBytes)
        {
            if (bytesPerSector < 512 || bytesPerSector > 4096 || (bytesPerSector & (bytesPerSector - 1)) != 0)
                throw new InvalidOperationException("Tamaño de sector no soportado: " + bytesPerSector);
            if (clusterBytes < bytesPerSector || clusterBytes > 65536 || (clusterBytes & (clusterBytes - 1)) != 0)
                throw new InvalidOperationException("Tamaño de clúster no válido: " + clusterBytes);
            if (totalSectors > uint.MaxValue)
                throw new InvalidOperationException("La partición supera el límite de 2 TiB de MBR/FAT32.");

            Fat32Layout L = new Fat32Layout();
            L.BytesPerSector = bytesPerSector;
            L.PartitionStartLba = startLba;
            L.TotalSectors = (uint)totalSectors;
            L.SectorsPerCluster = clusterBytes / bytesPerSector;
            L.AlignmentBytes = alignBytes;

            long align = Math.Max(1, alignBytes / bytesPerSector);
            // Con 16 bits de sectores reservados la alineación debe caber (siempre cabe con 512 B/sector).
            if (align + MinReservedSectors > 65535) align = 1;
            long spc = L.SectorsPerCluster;
            long entriesPerSector = bytesPerSector / 4;
            long rsvd, clusters, needed;

            // needed(fat) no crece al aumentar fat (más FAT ⇒ menos datos ⇒ menos clústeres), así que:
            // 1) se sube fat hasta que alcance para todos los clústeres;
            // 2) se baja mientras siga alcanzando ⇒ la FAT más pequeña válida (cero sectores desperdiciados).
            long fat = 0;
            for (int guard = 0; guard < 64; guard++)
            {
                Evaluate(startLba, totalSectors, spc, entriesPerSector, align, fat, out rsvd, out clusters, out needed);
                if (needed <= fat) break;
                fat = needed;
            }
            while (fat > 1)
            {
                Evaluate(startLba, totalSectors, spc, entriesPerSector, align, fat - 1, out rsvd, out clusters, out needed);
                if (needed > fat - 1) break;
                fat--;
            }
            Evaluate(startLba, totalSectors, spc, entriesPerSector, align, fat, out rsvd, out clusters, out needed);
            if (needed > fat) throw new InvalidOperationException("No se pudo calcular el tamaño de la FAT.");

            L.ReservedSectors = (int)rsvd;
            L.FatSectors = (uint)fat;
            L.ClusterCount = (uint)Math.Min(clusters, uint.MaxValue);

            if (clusters < MinClusters + ClusterMargin)
                throw new GeometryException("Con clústeres de " + Units.Cluster(clusterBytes) +
                    " sólo caben " + Units.Count(clusters) + " clústeres; FAT32 necesita al menos " +
                    Units.Count(MinClusters + ClusterMargin) + ".", true);
            if (clusters > MaxClusters - ClusterMargin)
                throw new GeometryException("Demasiados clústeres para FAT32; usa un clúster mayor.", false);
            return L;
        }

        /// <summary>Para un tamaño de FAT dado: sectores reservados (alineando los datos), clústeres y FAT necesaria.</summary>
        private static void Evaluate(long startLba, long totalSectors, long spc, long entriesPerSector, long align,
            long fat, out long rsvd, out long clusters, out long needed)
        {
            long end = startLba + MinReservedSectors + NumFats * fat;
            long alignedEnd = (end + align - 1) / align * align;
            rsvd = alignedEnd - startLba - NumFats * fat;
            long data = totalSectors - rsvd - NumFats * fat;
            if (data <= spc) throw new GeometryException("La partición es demasiado pequeña para FAT32.", false);
            clusters = data / spc;
            needed = (clusters + 2 + entriesPerSector - 1) / entriesPerSector;
        }

        /// <summary>
        /// Igual que Compute pero, si el clúster pedido deja pocos clústeres (tarjetas pequeñas),
        /// lo reduce a la mitad hasta que sea válido. note recibe la explicación del ajuste.
        /// </summary>
        public static Fat32Layout ComputeBest(int bytesPerSector, long startLba, long totalSectors, int clusterBytes,
            long alignBytes, out string note)
        {
            note = null;
            int c = clusterBytes;
            GeometryException first = null;
            while (c >= bytesPerSector)
            {
                try
                {
                    Fat32Layout L = Compute(bytesPerSector, startLba, totalSectors, c, alignBytes);
                    if (c != clusterBytes)
                        note = "El volumen es pequeño para clústeres de " + Units.Cluster(clusterBytes) +
                               "; se usará " + Units.Cluster(c) + ".";
                    return L;
                }
                catch (GeometryException ex)
                {
                    if (!ex.Retryable) throw;
                    if (first == null) first = ex;
                }
                c /= 2;
            }
            if (first != null) throw first;
            throw new InvalidOperationException("No hay geometría FAT32 válida para este volumen.");
        }

        public string Describe()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("  Inicio de partición : LBA " + PartitionStartLba + " (" + Units.Binary(PartitionOffsetBytes) + ")");
            sb.AppendLine("  Sectores totales    : " + Units.Count(TotalSectors) + " × " + BytesPerSector + " B");
            sb.AppendLine("  Tamaño de clúster   : " + Units.Cluster(ClusterBytes) + " (" + SectorsPerCluster + " sectores)");
            sb.AppendLine("  Sectores reservados : " + ReservedSectors);
            sb.AppendLine("  FAT                 : 2 × " + Units.Count(FatSectors) + " sectores");
            sb.AppendLine("  Clústeres           : " + Units.Count(ClusterCount));
            sb.AppendLine("  Espacio utilizable  : " + Units.Binary(UsableBytes) + " (" + Units.Decimal(UsableBytes) + ")");
            sb.Append("  Área de datos       : offset " + Units.Binary(DataOffsetBytes) +
                      (DataAligned ? " (alineada a " + Units.Binary(AlignmentBytes) + ")" : " (sin alinear)"));
            return sb.ToString();
        }
    }

    internal static class Fat32Structures
    {
        public const string OemName = "MSWIN4.1";
        public const byte MediaDescriptor = 0xF8;
        public const uint FsInfoLeadSig = 0x41615252;
        public const uint FsInfoStrucSig = 0x61417272;
        public const uint FsInfoTrailSig = 0xAA550000;
        public const int BackupBootSector = 6;
        public const int FsInfoSector = 1;

        private const string BootMessage =
            "\r\nEsta tarjeta no es de arranque (FAT32 - Format3DS).\r\nRetire el medio y reinicie.\r\n";

        /// <summary>Etiqueta válida para FAT: hasta 11 caracteres ASCII imprimibles, en mayúsculas.</summary>
        public static string NormalizeLabel(string label, out string error)
        {
            error = null;
            string s = (label ?? "").Trim().ToUpperInvariant();
            if (s.Length > 11) { error = "La etiqueta admite como máximo 11 caracteres."; return null; }
            const string forbidden = "\"*+,./:;<=>?[\\]|";
            foreach (char c in s)
            {
                if (c < 0x20 || c > 0x7E)
                {
                    error = "La etiqueta sólo admite letras sin acentos, números, espacios y símbolos básicos.";
                    return null;
                }
                if (forbidden.IndexOf(c) >= 0) { error = "Carácter no permitido en la etiqueta: " + c; return null; }
            }
            return s;
        }

        public static uint MakeVolumeId(DateTime t)
        {
            // Algoritmo clásico de MS-DOS: mezcla fecha y hora.
            int lo = ((t.Month << 8) | t.Day) + ((t.Second << 8) | (t.Millisecond / 10));
            int hi = ((t.Hour << 8) | t.Minute) + t.Year;
            return (uint)(((hi & 0xFFFF) << 16) | (lo & 0xFFFF));
        }

        public static byte[] BuildBootSector(Fat32Layout L, string label, uint volumeId)
        {
            byte[] b = new byte[L.BytesPerSector];
            b[0] = 0xEB; b[1] = 0x58; b[2] = 0x90;
            Encoding.ASCII.GetBytes(OemName, 0, 8, b, 3);
            LE.U16(b, 11, L.BytesPerSector);
            b[13] = (byte)L.SectorsPerCluster;
            LE.U16(b, 14, L.ReservedSectors);
            b[16] = (byte)Fat32Layout.NumFats;
            LE.U16(b, 17, 0);                       // RootEntCnt (0 en FAT32)
            LE.U16(b, 19, 0);                       // TotSec16
            b[21] = MediaDescriptor;
            LE.U16(b, 22, 0);                       // FATSz16
            LE.U16(b, 24, 63);                      // sectores por pista (geometría LBA estándar)
            LE.U16(b, 26, 255);                     // cabezas
            LE.U32(b, 28, (uint)L.PartitionStartLba);
            LE.U32(b, 32, L.TotalSectors);
            LE.U32(b, 36, L.FatSectors);
            LE.U16(b, 40, 0);                       // ExtFlags: FAT reflejada
            LE.U16(b, 42, 0);                       // versión 0.0
            LE.U32(b, 44, 2);                       // clúster del directorio raíz
            LE.U16(b, 48, FsInfoSector);
            LE.U16(b, 50, BackupBootSector);
            b[64] = 0x80;                           // número de unidad BIOS
            b[66] = 0x29;                           // firma de BPB extendido
            LE.U32(b, 67, volumeId);
            byte[] lab = PadName(string.IsNullOrEmpty(label) ? "NO NAME" : label);
            Buffer.BlockCopy(lab, 0, b, 71, 11);
            Encoding.ASCII.GetBytes("FAT32   ", 0, 8, b, 82);

            // Código de arranque mínimo (x86 real): muestra un mensaje y detiene la CPU.
            byte[] code =
            {
                0xFA, 0x31, 0xC0, 0x8E, 0xD0, 0xBC, 0x00, 0x7C, 0xFB, 0x8E, 0xD8, // cli; ss=0; sp=7C00; sti; ds=0
                0xBE, 0x79, 0x7C,                                                 // mov si, 7C00h+121 (mensaje)
                0xAC, 0x84, 0xC0, 0x74, 0x09,                                     // lp: lodsb; test al,al; jz hang
                0xB4, 0x0E, 0xBB, 0x07, 0x00, 0xCD, 0x10, 0xEB, 0xF2,             // int 10h teletipo; jmp lp
                0xF4, 0xEB, 0xFD                                                  // hang: hlt; jmp hang
            };
            Buffer.BlockCopy(code, 0, b, 90, code.Length);          // 90 + 31 = 121
            byte[] msg = Encoding.ASCII.GetBytes(BootMessage);
            Buffer.BlockCopy(msg, 0, b, 121, Math.Min(msg.Length, 510 - 121 - 1));
            b[510] = 0x55; b[511] = 0xAA;
            return b;
        }

        public static byte[] BuildFsInfo(Fat32Layout L)
        {
            byte[] b = new byte[L.BytesPerSector];
            LE.U32(b, 0, FsInfoLeadSig);
            LE.U32(b, 484, FsInfoStrucSig);
            LE.U32(b, 488, L.ClusterCount - 1);     // libres: todos menos el del directorio raíz
            LE.U32(b, 492, 3);                      // siguiente clúster libre sugerido
            LE.U32(b, 508, FsInfoTrailSig);
            return b;
        }

        public static byte[] BuildFirstFatSector(Fat32Layout L)
        {
            byte[] b = new byte[L.BytesPerSector];
            LE.U32(b, 0, 0x0FFFFF00u | MediaDescriptor);  // FAT[0]: descriptor de medio
            LE.U32(b, 4, 0x0FFFFFFF);                      // FAT[1]: EOC + "desmontado limpio" + "sin errores"
            LE.U32(b, 8, 0x0FFFFFFF);                      // FAT[2]: fin de cadena del directorio raíz
            return b;
        }

        public static byte[] BuildRootDirSector(Fat32Layout L, string label, DateTime now)
        {
            byte[] b = new byte[L.BytesPerSector];
            if (string.IsNullOrEmpty(label)) return b;
            Buffer.BlockCopy(PadName(label), 0, b, 0, 11);
            b[11] = 0x08;                                   // ATTR_VOLUME_ID
            int time = (now.Hour << 11) | (now.Minute << 5) | (now.Second / 2);
            int date = ((Math.Max(now.Year, 1980) - 1980) << 9) | (now.Month << 5) | now.Day;
            LE.U16(b, 14, time); LE.U16(b, 16, date);       // creación
            LE.U16(b, 18, date);                            // último acceso
            LE.U16(b, 22, time); LE.U16(b, 24, date);       // modificación
            return b;
        }

        private static byte[] PadName(string s)
        {
            byte[] r = new byte[11];
            for (int i = 0; i < 11; i++) r[i] = (byte)(i < s.Length ? s[i] : ' ');
            return r;
        }
    }

    /// <summary>MBR con una única partición primaria FAT32 (LBA, tipo 0x0C), como exige la 3DS.</summary>
    internal static class Mbr
    {
        public const byte TypeFat32Lba = 0x0C;

        public static byte[] Build(int sectorSize, long startLba, uint sectorCount, uint diskSignature)
        {
            byte[] b = new byte[sectorSize];
            LE.U32(b, 440, diskSignature);
            SetEntry(b, 0, startLba, sectorCount, TypeFat32Lba);
            b[510] = 0x55; b[511] = 0xAA;
            return b;
        }

        public static void SetEntry(byte[] mbr, int slot, long startLba, uint count, byte type)
        {
            int o = 446 + slot * 16;
            mbr[o] = 0x00;                                   // no activa (la 3DS no la necesita)
            byte[] chs = Chs(startLba);
            Buffer.BlockCopy(chs, 0, mbr, o + 1, 3);
            mbr[o + 4] = type;
            chs = Chs(startLba + count - 1);
            Buffer.BlockCopy(chs, 0, mbr, o + 5, 3);
            LE.U32(mbr, o + 8, (uint)startLba);
            LE.U32(mbr, o + 12, count);
        }

        public static byte[] Chs(long lba)
        {
            const int heads = 255, spt = 63;
            long c = lba / (heads * spt);
            if (c > 1023) return new byte[] { 0xFE, 0xFF, 0xFF };
            int h = (int)((lba / spt) % heads);
            int s = (int)(lba % spt) + 1;
            return new byte[] { (byte)h, (byte)(((c >> 2) & 0xC0) | (uint)s), (byte)(c & 0xFF) };
        }

        public sealed class Entry
        {
            public int Slot;
            public byte Status;
            public byte Type;
            public uint StartLba;
            public uint Count;
        }

        /// <summary>Lee las 4 entradas primarias. Devuelve null si el sector 0 no parece un MBR.</summary>
        public static List<Entry> Parse(byte[] sector0, out string problem)
        {
            problem = null;
            if (sector0.Length < 512 || sector0[510] != 0x55 || sector0[511] != 0xAA)
            {
                problem = "el sector 0 no contiene una tabla de particiones MBR";
                return null;
            }
            if (LooksLikeBootSector(sector0))
            {
                problem = "la tarjeta no tiene tabla de particiones (formato \"superfloppy\")";
                return null;
            }
            List<Entry> list = new List<Entry>();
            for (int i = 0; i < 4; i++)
            {
                int o = 446 + i * 16;
                Entry e = new Entry();
                e.Slot = i;
                e.Status = sector0[o];
                e.Type = sector0[o + 4];
                e.StartLba = LE.U32(sector0, o + 8);
                e.Count = LE.U32(sector0, o + 12);
                if (e.Status != 0x00 && e.Status != 0x80)
                {
                    problem = "la tabla de particiones MBR está dañada";
                    return null;
                }
                if (e.Type != 0 && e.Count != 0) list.Add(e);
            }
            return list;
        }

        private static bool LooksLikeBootSector(byte[] s)
        {
            if (!(s[0] == 0xEB && s[2] == 0x90) && s[0] != 0xE9) return false;
            string oem = Encoding.ASCII.GetString(s, 3, 8);
            string fs16 = Encoding.ASCII.GetString(s, 54, 8);
            string fs32 = Encoding.ASCII.GetString(s, 82, 8);
            return oem.StartsWith("EXFAT") || oem.StartsWith("NTFS") || fs16.StartsWith("FAT") ||
                   fs32.StartsWith("FAT32") || LE.U16(s, 11) == 512 && s[13] != 0 && s[16] != 0 && s[21] >= 0xF0;
        }
    }
}
