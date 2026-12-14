// Format3DS - Validator.cs: verificación independiente del resultado leyendo de nuevo el dispositivo.
// Interpreta el disco desde cero (no reutiliza los valores calculados) para detectar cualquier error.

using System;
using System.Collections.Generic;
using System.Text;

namespace Format3DS
{
    internal sealed class ValidationReport
    {
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Info = new List<string>();
        public bool Ok { get { return Errors.Count == 0; } }
        public uint ClusterCount;
        public int ClusterBytes;

        public void Check(bool condition, string error) { if (!condition) Errors.Add(error); }
    }

    internal static class Fat32Validator
    {
        /// <summary>
        /// Valida MBR (si expectMbr) + sistema FAT32 en partitionStartLba.
        /// fatCompareBytes: cuántos bytes iniciales de cada FAT se comparan (0 = la FAT entera).
        /// </summary>
        public static ValidationReport Validate(IBlockDevice dev, bool expectMbr, long partitionStartLba,
            long alignBytes, long fatCompareBytes)
        {
            ValidationReport r = new ValidationReport();
            int ss = dev.SectorSize;
            long partSectors = 0;

            if (expectMbr)
            {
                byte[] mbr = BlockIO.ReadSectors(dev, 0, ss);
                r.Check(mbr[510] == 0x55 && mbr[511] == 0xAA, "MBR: falta la firma 55AA.");
                int fatEntries = 0;
                for (int i = 0; i < 4; i++)
                {
                    int o = 446 + i * 16;
                    byte type = mbr[o + 4];
                    uint start = LE.U32(mbr, o + 8), count = LE.U32(mbr, o + 12);
                    if (type == 0 && count == 0) continue;
                    if (start == partitionStartLba)
                    {
                        fatEntries++;
                        if (i != 0) r.Warnings.Add("MBR: la partición FAT32 no está en la primera entrada de la tabla.");
                        r.Check(type == 0x0C, "MBR: tipo de partición 0x" + type.ToString("X2") + " (se esperaba 0x0C).");
                        r.Check(mbr[o] == 0x00 || mbr[o] == 0x80, "MBR: indicador de arranque no válido.");
                        r.Check((long)start + count <= dev.Size / ss, "MBR: la partición sobrepasa el final del disco.");
                        partSectors = count;
                    }
                }
                r.Check(fatEntries == 1, "MBR: no se encontró exactamente una partición en LBA " + partitionStartLba + ".");
            }

            byte[] bs = BlockIO.ReadSectors(dev, partitionStartLba * ss, ss);
            r.Check(bs[0] == 0xEB && bs[2] == 0x90 || bs[0] == 0xE9, "BPB: instrucción de salto inicial no válida.");
            r.Check(bs[510] == 0x55 && bs[511] == 0xAA, "BPB: falta la firma 55AA.");
            int bps = LE.U16(bs, 11);
            int spc = bs[13];
            int rsvd = LE.U16(bs, 14);
            int nfats = bs[16];
            int rootEnt = LE.U16(bs, 17);
            int tot16 = LE.U16(bs, 19);
            int fat16 = LE.U16(bs, 22);
            uint hidden = LE.U32(bs, 28);
            uint tot32 = LE.U32(bs, 32);
            uint fatsz = LE.U32(bs, 36);
            int extFlags = LE.U16(bs, 40);
            int fsVer = LE.U16(bs, 42);
            uint rootClus = LE.U32(bs, 44);
            int fsInfo = LE.U16(bs, 48);
            int bkBoot = LE.U16(bs, 50);
            string fsType = Encoding.ASCII.GetString(bs, 82, 8);

            r.Check(bps == ss, "BPB: bytes por sector " + bps + " no coincide con el dispositivo (" + ss + ").");
            r.Check(spc >= 1 && spc <= 128 && (spc & (spc - 1)) == 0, "BPB: sectores por clúster no válido: " + spc);
            r.Check(bps * spc <= 65536, "BPB: clúster mayor de 64 KB.");
            r.Check(rsvd >= 9, "BPB: muy pocos sectores reservados: " + rsvd);
            r.Check(nfats == 2, "BPB: número de FAT distinto de 2.");
            r.Check(rootEnt == 0 && tot16 == 0 && fat16 == 0, "BPB: campos FAT12/16 no son cero.");
            r.Check(bs[21] == 0xF8, "BPB: descriptor de medio distinto de F8.");
            r.Check(hidden == partitionStartLba, "BPB: sectores ocultos (" + hidden + ") ≠ inicio de partición.");
            r.Check(tot32 > 0, "BPB: total de sectores es 0.");
            if (partSectors > 0) r.Check(tot32 == partSectors, "BPB: total de sectores ≠ tamaño de la partición.");
            r.Check((partitionStartLba + (long)tot32) * ss <= dev.Size, "BPB: el volumen sobrepasa el disco.");
            r.Check(extFlags == 0 && fsVer == 0, "BPB: ExtFlags/FSVer no son cero.");
            r.Check(rootClus == 2, "BPB: el directorio raíz no está en el clúster 2.");
            r.Check(fsInfo == 1 && bkBoot == 6, "BPB: FSInfo/copia de arranque fuera de su lugar estándar.");
            r.Check(bs[66] == 0x29, "BPB: falta la firma de BPB extendido (0x29).");
            r.Check(fsType == "FAT32   ", "BPB: tipo de sistema de archivos \"" + fsType + "\".");
            if (!r.Ok) return r;

            long dataStart = rsvd + 2L * fatsz;
            long clusters = (tot32 - dataStart) / spc;
            r.ClusterCount = (uint)clusters;
            r.ClusterBytes = bps * spc;
            r.Check(clusters >= Fat32Layout.MinClusters, "Clústeres insuficientes para FAT32: " + clusters);
            r.Check(clusters <= Fat32Layout.MaxClusters, "Demasiados clústeres para FAT32: " + clusters);
            r.Check((long)fatsz * bps / 4 >= clusters + 2, "La FAT es demasiado pequeña para " + clusters + " clústeres.");
            long dataOffset = (partitionStartLba + dataStart) * ss;
            if (alignBytes > 0 && dataOffset % alignBytes != 0)
                r.Warnings.Add("El área de datos no está alineada a " + Units.Binary(alignBytes) + ".");

            // Copia de seguridad del sector de arranque.
            long p = partitionStartLba * ss;
            byte[] bk = BlockIO.ReadSectors(dev, p + (long)bkBoot * ss, ss);
            r.Check(Same(bs, bk), "La copia del sector de arranque (sector 6) no coincide.");

            // FSInfo y su copia.
            byte[] fi = BlockIO.ReadSectors(dev, p + (long)fsInfo * ss, ss);
            byte[] fiBk = BlockIO.ReadSectors(dev, p + (long)(bkBoot + 1) * ss, ss);
            r.Check(LE.U32(fi, 0) == 0x41615252 && LE.U32(fi, 484) == 0x61417272 && LE.U32(fi, 508) == 0xAA550000,
                "FSInfo: firmas incorrectas.");
            uint free = LE.U32(fi, 488);
            r.Check(free == 0xFFFFFFFF || free <= clusters, "FSInfo: contador de clústeres libres imposible.");
            r.Check(Same(fi, fiBk), "La copia de FSInfo (sector 7) no coincide.");

            // Primeras entradas de la FAT y comparación FAT1/FAT2.
            long fat1 = p + (long)rsvd * ss, fat2 = fat1 + (long)fatsz * ss;
            long fatBytes = (long)fatsz * ss;
            long cmp = fatCompareBytes <= 0 ? fatBytes : Math.Min(fatBytes, fatCompareBytes);
            cmp -= cmp % ss;
            byte[] a = new byte[(int)Math.Min(cmp, BlockIO.ChunkSize)];
            byte[] b = new byte[a.Length];
            bool firstChunk = true;
            for (long off = 0; off < cmp; off += a.Length)
            {
                int n = (int)Math.Min(a.Length, cmp - off);
                dev.Read(fat1 + off, a, 0, n);
                dev.Read(fat2 + off, b, 0, n);
                if (firstChunk)
                {
                    r.Check(LE.U32(a, 0) == 0x0FFFFFF8, "FAT[0] = 0x" + LE.U32(a, 0).ToString("X8") + " (se esperaba 0x0FFFFFF8).");
                    r.Check((LE.U32(a, 4) & 0x0FFFFFFF) >= 0x0FFFFFF8, "FAT[1] no es un marcador de fin de cadena.");
                    r.Check((LE.U32(a, 8) & 0x0FFFFFFF) >= 0x0FFFFFF8, "FAT[2] (directorio raíz) no termina la cadena.");
                    for (int i = 12; i < n; i++)
                        if (a[i] != 0) { r.Errors.Add("La FAT contiene clústeres ocupados en un volumen recién creado."); break; }
                    firstChunk = false;
                }
                else
                {
                    for (int i = 0; i < n; i++)
                        if (a[i] != 0) { r.Errors.Add("La FAT contiene datos residuales (offset " + (off + i) + ")."); break; }
                }
                for (int i = 0; i < n; i++)
                    if (a[i] != b[i]) { r.Errors.Add("FAT1 y FAT2 difieren en el offset " + (off + i) + "."); break; }
                if (!r.Ok) break;
            }

            // Directorio raíz: sólo puede contener la etiqueta de volumen.
            byte[] root = BlockIO.ReadSectors(dev, p + dataStart * ss, ss);
            if (root[0] != 0)
            {
                r.Check(root[11] == 0x08, "El directorio raíz no está vacío.");
                for (int i = 32; i < root.Length; i++)
                    if (root[i] != 0) { r.Errors.Add("El directorio raíz contiene entradas inesperadas."); break; }
                r.Info.Add("Etiqueta en el directorio raíz: \"" + Encoding.ASCII.GetString(root, 0, 11).TrimEnd() + "\"");
            }

            r.Info.Add("FAT32 válido: " + Units.Count(clusters) + " clústeres de " + Units.Cluster(bps * spc) + ".");
            return r;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
