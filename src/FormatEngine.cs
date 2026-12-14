// Format3DS - FormatEngine.cs: secuencia completa de formateo sobre un IBlockDevice.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Format3DS
{
    internal interface IJobHost
    {
        void Log(string message);
        /// <summary>fraction en [0,1]; negativo = indeterminado. detail puede ser null.</summary>
        void Progress(string phase, double fraction, string detail);
        /// <summary>El usuario pidió cancelar: se omiten las fases largas opcionales.</summary>
        bool CancelRequested { get; }
        bool Ask(string question);
    }

    internal sealed class FormatOptions
    {
        public const long DefaultAlignment = 4L * 1024 * 1024;   // unidad de borrado típica de SDHC/SDXC

        public bool Repartition = true;
        public int ClusterBytes = 32768;
        public string Label = "3DS";
        public bool CapacityTest = true;
        public bool FullErase;
        public long AlignBytes = DefaultAlignment;
    }

    internal sealed class FormatResult
    {
        public Fat32Layout Layout;
        public ValidationReport Report;
        public CapacityTestResult Capacity;
        public bool EraseSkipped;
        public string DriveRoot;            // p. ej. "E:\" cuando Windows monta el volumen
    }

    internal sealed class UserAbortException : Exception
    {
        public UserAbortException(string message) : base(message) { }
    }

    internal static class FormatEngine
    {
        public const long MaxMbrBytes = 0xFFFFFFFFL * 512;

        /// <summary>Calcula la partición destino sin escribir nada (sirve también para la vista previa).</summary>
        public static Fat32Layout Plan(IBlockDevice dev, FormatOptions opt, out string note, out int keepSlot)
        {
            int ss = dev.SectorSize;
            long totalSectors = dev.Size / ss;
            keepSlot = -1;
            if (opt.Repartition)
            {
                long start = opt.AlignBytes / ss;
                if (dev.Size > MaxMbrBytes + opt.AlignBytes)
                    throw new InvalidOperationException("La tarjeta supera 2 TiB: MBR/FAT32 no pueden direccionarla.");
                long count = Math.Min(totalSectors - start, uint.MaxValue);
                return Fat32Layout.ComputeBest(ss, start, count, opt.ClusterBytes, opt.AlignBytes, out note);
            }

            string problem;
            List<Mbr.Entry> entries = Mbr.Parse(BlockIO.ReadSectors(dev, 0, ss), out problem);
            if (entries == null)
                throw new InvalidOperationException("No se puede conservar la partición: " + problem +
                    ". Usa el modo \"Reparticionar\".");
            if (entries.Count == 0)
                throw new InvalidOperationException("La tarjeta no tiene particiones. Usa el modo \"Reparticionar\".");
            Mbr.Entry e = entries[0];
            if (e.Type == 0xEE)
                throw new InvalidOperationException("La tarjeta usa GPT y la 3DS sólo lee MBR. Usa el modo \"Reparticionar\".");
            if (e.Type == 0x05 || e.Type == 0x0F || e.Type == 0x85)
                throw new InvalidOperationException("La primera partición es extendida. Usa el modo \"Reparticionar\".");
            if (e.StartLba == 0 || (long)e.StartLba + e.Count > totalSectors)
                throw new InvalidOperationException("La primera partición tiene límites no válidos. Usa el modo \"Reparticionar\".");
            keepSlot = e.Slot;
            return Fat32Layout.ComputeBest(ss, e.StartLba, e.Count, opt.ClusterBytes, opt.AlignBytes, out note);
        }

        public static FormatResult Run(IBlockDevice dev, FormatOptions opt, IJobHost host)
        {
            FormatResult res = new FormatResult();
            int ss = dev.SectorSize;
            DateTime now = DateTime.Now;

            // 1. Planificación (sólo lectura): cualquier error aquí deja la tarjeta intacta.
            string note;
            int keepSlot;
            Fat32Layout L = Plan(dev, opt, out note, out keepSlot);
            res.Layout = L;
            if (note != null) host.Log("AVISO: " + note);
            host.Log("Geometría FAT32 calculada:\r\n" + L.Describe());

            // 2. Prueba de capacidad real (sólo al reparticionar: escribe por toda la tarjeta).
            if (opt.CapacityTest && opt.Repartition)
            {
                CapacityTestResult cap = CapacityTest.Run(dev, host);
                res.Capacity = cap;
                if (cap.Cancelled) host.Log("Prueba de capacidad omitida por el usuario.");
                else if (cap.Passed) host.Log("Prueba de capacidad superada: " + cap.Blocks + " de " + cap.Blocks + " bloques correctos.");
                else
                {
                    string msg = "La prueba de capacidad FALLÓ: " + cap.Failed + " de " + cap.Blocks +
                                 " bloques no se conservaron" +
                                 (cap.Overwritten > 0 ? " (" + cap.Overwritten + " fueron sobrescritos por otras direcciones)" : "") +
                                 ".\r\nPrimer fallo en " + Units.Binary(cap.FirstBadOffset) + " de " + Units.Binary(dev.Size) + ".";
                    host.Log("ERROR: " + msg);
                    bool go = host.Ask(msg + "\r\n\r\nEsta microSD es muy probablemente FALSA y perderá datos en la 3DS." +
                                       "\r\nSe recomienda devolverla.\r\n\r\n¿Formatearla de todos modos?");
                    if (!go) throw new UserAbortException("Formateo cancelado: la tarjeta no superó la prueba de capacidad.");
                    host.Log("El usuario decidió continuar pese al fallo de capacidad.");
                }
            }

            // 3. Borrado completo opcional.
            if (opt.FullErase)
            {
                long from = opt.Repartition ? 0 : L.PartitionOffsetBytes;
                long len = opt.Repartition ? dev.Size / ss * ss : (long)L.TotalSectors * ss;
                if (host.CancelRequested) { res.EraseSkipped = true; host.Log("Borrado completo omitido."); }
                else
                {
                    host.Log("Borrado completo: escribiendo ceros en " + Units.Binary(len) + "…");
                    long done = Zero(dev, from, len, "Borrado completo", host, true);
                    res.EraseSkipped = done < len;
                    host.Log(res.EraseSkipped
                        ? "Borrado completo detenido por el usuario tras " + Units.Binary(done) + "; se continúa con el formato rápido."
                        : "Borrado completo terminado.");
                }
            }

            // 4. Limpieza de restos de tablas anteriores (MBR/GPT primaria y GPT de respaldo al final).
            if (opt.Repartition)
            {
                host.Progress("Limpiando tablas de particiones antiguas", -1, null);
                BlockIO.ZeroFill(dev, 0, L.PartitionOffsetBytes, null);
                long tail = Math.Min(1024 * 1024, dev.Size / ss * ss - (L.DataOffsetBytes + L.ClusterBytes));
                tail -= tail % ss;
                if (tail > 0) BlockIO.ZeroFill(dev, dev.Size / ss * ss - tail, tail, null);
            }

            // 5. Sistema de archivos FAT32.
            WriteFileSystem(dev, L, opt.Label, now, host);

            // 6. Tabla de particiones (al final: hasta aquí Windows no ve ningún volumen nuevo).
            host.Progress("Escribiendo tabla de particiones", -1, null);
            if (opt.Repartition)
            {
                byte[] sig = new byte[4];
                using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(sig);
                uint diskSig = BitConverter.ToUInt32(sig, 0);
                if (diskSig == 0) diskSig = 0x3D5F0A7Bu;
                dev.Write(0, Mbr.Build(ss, L.PartitionStartLba, L.TotalSectors, diskSig), 0, ss);
                host.Log("MBR escrito: 1 partición primaria FAT32 LBA (0x0C) desde " + Units.Binary(L.PartitionOffsetBytes) + ".");
            }
            else
            {
                byte[] mbr = BlockIO.ReadSectors(dev, 0, ss);
                int o = 446 + keepSlot * 16;
                if (mbr[o + 4] != Mbr.TypeFat32Lba)
                {
                    host.Log("Tipo de partición cambiado de 0x" + mbr[o + 4].ToString("X2") + " a 0x0C (FAT32 LBA).");
                    mbr[o + 4] = Mbr.TypeFat32Lba;
                    dev.Write(0, mbr, 0, ss);
                }
            }
            dev.Flush();

            // 7. Verificación independiente releyendo la tarjeta.
            host.Progress("Verificando", -1, null);
            ValidationReport rep = Fat32Validator.Validate(dev, true, L.PartitionStartLba, opt.AlignBytes, 1024 * 1024);
            res.Report = rep;
            foreach (string w in rep.Warnings) host.Log("AVISO: " + w);
            if (!rep.Ok)
                throw new InvalidOperationException("La verificación posterior falló:\r\n  " + string.Join("\r\n  ", rep.Errors.ToArray()));
            if (rep.ClusterCount != L.ClusterCount)
                throw new InvalidOperationException("La verificación posterior falló: recuento de clústeres inesperado.");
            host.Log("Verificación de estructuras correcta (MBR, BPB, copia de arranque, FSInfo, FAT1 = FAT2, raíz).");
            return res;
        }

        private static void WriteFileSystem(IBlockDevice dev, Fat32Layout L, string label, DateTime now, IJobHost host)
        {
            int ss = L.BytesPerSector;
            long p = L.PartitionOffsetBytes;
            long fat1 = p + L.FatStartLba * ss;
            long fat2 = fat1 + (long)L.FatSectors * ss;
            long root = p + L.DataStartLba * ss;

            // Primero se ponen a cero las áreas reservada, FAT y raíz (el sector de arranque queda a cero
            // hasta el final, así un formateo interrumpido nunca parece un volumen válido).
            long metaLen = L.DataStartLba * ss + L.ClusterBytes;
            host.Log("Inicializando áreas reservada, FAT y directorio raíz (" + Units.Binary(metaLen) + ")…");
            Zero(dev, p, metaLen, "Escribiendo tablas FAT", host, false);

            byte[] fatHead = Fat32Structures.BuildFirstFatSector(L);
            dev.Write(fat1, fatHead, 0, ss);
            dev.Write(fat2, fatHead, 0, ss);
            dev.Write(root, Fat32Structures.BuildRootDirSector(L, label, now), 0, ss);

            byte[] fsinfo = Fat32Structures.BuildFsInfo(L);
            dev.Write(p + (long)Fat32Structures.FsInfoSector * ss, fsinfo, 0, ss);
            dev.Write(p + (long)(Fat32Structures.BackupBootSector + 1) * ss, fsinfo, 0, ss);

            uint volId = Fat32Structures.MakeVolumeId(now);
            byte[] boot = Fat32Structures.BuildBootSector(L, label, volId);
            dev.Write(p + (long)Fat32Structures.BackupBootSector * ss, boot, 0, ss);
            dev.Flush();
            dev.Write(p, boot, 0, ss);
            dev.Flush();
            host.Log("Sistema de archivos FAT32 escrito (número de serie " + (volId >> 16).ToString("X4") + "-" +
                     (volId & 0xFFFF).ToString("X4") + ", etiqueta \"" + (string.IsNullOrEmpty(label) ? "NO NAME" : label) + "\").");
        }

        /// <summary>Escribe ceros con progreso, velocidad y tiempo restante. Devuelve los bytes escritos.</summary>
        private static long Zero(IBlockDevice dev, long offset, long length, string phase, IJobHost host, bool cancellable)
        {
            Stopwatch sw = Stopwatch.StartNew();
            long lastReport = -1;
            return BlockIO.ZeroFill(dev, offset, length, delegate(long done)
            {
                long ms = sw.ElapsedMilliseconds;
                if (ms - lastReport >= 200 || done == length)
                {
                    lastReport = ms;
                    double secs = Math.Max(0.001, ms / 1000.0);
                    double speed = done / secs;
                    string detail = Units.Binary(done) + " de " + Units.Binary(length) + " · " +
                                    (speed / 1048576).ToString("0.0") + " MiB/s";
                    if (done < length && speed > 0)
                    {
                        TimeSpan eta = TimeSpan.FromSeconds((length - done) / speed);
                        detail += " · quedan " + (eta.TotalHours >= 1 ? ((int)eta.TotalHours) + " h " : "") +
                                  eta.Minutes + " min " + eta.Seconds + " s";
                    }
                    host.Progress(phase, (double)done / length, detail);
                }
                return !(cancellable && host.CancelRequested);
            });
        }
    }
}
