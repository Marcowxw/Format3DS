// Format3DS - SelfTest.cs: pruebas automáticas sobre imágenes de disco (no tocan ningún disco real).
// Uso: Format3DS.Tests.exe <carpeta_temporal>

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Format3DS
{
    internal sealed class ConsoleHost : IJobHost
    {
        public bool Verbose;
        public bool AnswerYes;
        public int Questions;
        public void Log(string message) { if (Verbose) Console.WriteLine("    | " + message.Replace("\r\n", "\r\n    | ")); }
        public void Progress(string phase, double fraction, string detail) { }
        public bool CancelRequested { get { return false; } }
        public bool Ask(string question) { Questions++; return AnswerYes; }
    }

    /// <summary>Dispositivo en memoria.</summary>
    internal sealed class MemoryDevice : IBlockDevice
    {
        public readonly byte[] Data;
        public MemoryDevice(int size) { Data = new byte[size]; }
        public long Size { get { return Data.Length; } }
        public int SectorSize { get { return 512; } }
        public void Write(long o, byte[] b, int i, int n) { BlockIO.CheckAligned(this, o, n); Buffer.BlockCopy(b, i, Data, (int)o, n); }
        public void Read(long o, byte[] b, int i, int n) { BlockIO.CheckAligned(this, o, n); Buffer.BlockCopy(Data, (int)o, b, i, n); }
        public void Flush() { }
        public void Dispose() { }
    }

    /// <summary>Tarjeta falsa: anuncia 'fakeSize' pero sólo tiene 'inner'. wrap=true da la vuelta; false descarta.</summary>
    internal sealed class FakeCard : IBlockDevice
    {
        private readonly MemoryDevice inner;
        private readonly long fakeSize;
        private readonly bool wrap;
        public FakeCard(MemoryDevice inner, long fakeSize, bool wrap) { this.inner = inner; this.fakeSize = fakeSize; this.wrap = wrap; }
        public long Size { get { return fakeSize; } }
        public int SectorSize { get { return 512; } }
        public void Write(long o, byte[] b, int i, int n)
        {
            BlockIO.CheckAligned(this, o, n);
            for (int k = 0; k < n; k += 512)
            {
                long p = o + k;
                if (p >= inner.Size) { if (!wrap) continue; p %= inner.Size; }
                inner.Write(p, b, i + k, 512);
            }
        }
        public void Read(long o, byte[] b, int i, int n)
        {
            BlockIO.CheckAligned(this, o, n);
            for (int k = 0; k < n; k += 512)
            {
                long p = o + k;
                if (p >= inner.Size) { if (!wrap) { Array.Clear(b, i + k, 512); continue; } p %= inner.Size; }
                inner.Read(p, b, i + k, 512);
            }
        }
        public void Flush() { }
        public void Dispose() { }
    }

    internal static class SelfTest
    {
        private static int passed, failed;

        private static void Expect(bool cond, string what)
        {
            if (cond) { passed++; Console.WriteLine("  [OK]   " + what); }
            else { failed++; Console.ForegroundColor = ConsoleColor.Red; Console.WriteLine("  [FALLO] " + what); Console.ResetColor(); }
        }

        private static int Main(string[] args)
        {
            verbose = Array.IndexOf(args, "-v") >= 0;
            if (verbose) args = Array.FindAll(args, delegate(string a) { return a != "-v"; });
            string dir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "Format3DS_tests");
            Directory.CreateDirectory(dir);
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine("Format3DS — pruebas automáticas (imágenes en " + dir + ")\r\n");

            Run("Geometría en tamaños reales de tarjeta", TestLayouts);
            Run("Estructuras binarias (BPB, código de arranque, FSInfo, MBR, CHS)", TestStructures);
            Run("Etiquetas de volumen", TestLabels);
            Run("Formateo completo de imágenes (reparticionar)", delegate { TestImages(dir); });
            Run("Modo conservar partición", delegate { TestKeepMode(dir); });
            Run("Limpieza de GPT antigua", delegate { TestGptWipe(dir); });
            Run("Filtro de dispositivos", TestDeviceFilter);
            Run("Rechazos de seguridad", TestRejections);
            Run("Prueba de capacidad (tarjetas auténticas y falsas)", TestCapacity);

            Console.WriteLine();
            Console.ForegroundColor = failed == 0 ? ConsoleColor.Green : ConsoleColor.Red;
            Console.WriteLine("Resultado: " + passed + " correctas, " + failed + " fallidas.");
            Console.ResetColor();
            return failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            Console.WriteLine("== " + name);
            try { test(); }
            catch (Exception ex) { Expect(false, "excepción inesperada: " + ex); }
        }

        // ---------------------------------------------------------------- geometría

        private static void TestLayouts()
        {
            // Capacidades reales típicas (bytes) de tarjetas "2 GB" … "1 TB".
            long[] sizes =
            {
                1977614336L, 3965190144L, 7948206080L, 15931539456L, 31914983424L, 63864569856L,
                127865454592L, 255869321216L, 511856082944L, 1023812157440L, 2199023255040L - 4194304L
            };
            foreach (long size in sizes)
            {
                long total = size / 512;
                long start = 8192;
                string note;
                Fat32Layout L = Fat32Layout.ComputeBest(512, start, total - start, 32768, 4194304, out note);
                bool ok = L.DataOffsetBytes % 4194304 == 0
                          && L.ReservedSectors >= 32 && L.ReservedSectors <= 65535
                          && (long)L.FatSectors * 128 >= (long)L.ClusterCount + 2
                          && (long)(L.FatSectors - 1) * 128 < (long)L.ClusterCount + 2 + 128 * 2 // FAT sin desperdicio notable
                          && L.ClusterCount >= Fat32Layout.MinClusters
                          && L.DataStartLba + (long)L.ClusterCount * L.SectorsPerCluster <= L.TotalSectors
                          && L.TotalSectors - L.DataStartLba - (long)L.ClusterCount * L.SectorsPerCluster < L.SectorsPerCluster;
                Expect(ok, string.Format("{0,9}: clúster {1,5}, rsvd {2,5}, FAT {3,9}, clústeres {4,12}{5}",
                    Units.Decimal(size), L.ClusterBytes, L.ReservedSectors, L.FatSectors, L.ClusterCount,
                    note != null ? "  (" + note + ")" : ""));
            }

            // Tarjetas pequeñas: el clúster se reduce automáticamente hasta ser FAT32 válido.
            string n2;
            Fat32Layout small = Fat32Layout.ComputeBest(512, 8192, 1000000000L / 512 - 8192, 32768, 4194304, out n2);
            Expect(small.ClusterBytes < 32768 && small.ClusterCount >= Fat32Layout.MinClusters + Fat32Layout.ClusterMargin && n2 != null,
                "1 GB: clúster reducido a " + small.ClusterBytes + " (" + small.ClusterCount + " clústeres)");

            // Alineación con inicio de partición no alineado (modo conservar, p. ej. LBA 63).
            Fat32Layout odd = Fat32Layout.Compute(512, 63, 15931539456L / 512 - 63, 32768, 4194304);
            Expect(odd.DataOffsetBytes % 4194304 == 0, "Partición en LBA 63: área de datos alineada igualmente");

            bool threw = false;
            try { Fat32Layout.ComputeBest(512, 8192, 20000, 32768, 4194304, out n2); }
            catch (InvalidOperationException) { threw = true; }
            Expect(threw, "Volumen diminuto (10 MB) rechazado");
        }

        // ---------------------------------------------------------------- estructuras

        private static void TestStructures()
        {
            Fat32Layout L = Fat32Layout.Compute(512, 8192, 63864569856L / 512 - 8192, 32768, 4194304);
            byte[] b = Fat32Structures.BuildBootSector(L, "3DS", 0x12345678);
            Expect(b[0] == 0xEB && b[1] == 0x58 && b[2] == 0x90, "Salto inicial EB 58 90 → código en 0x5A");
            Expect(Encoding.ASCII.GetString(b, 3, 8) == "MSWIN4.1", "OEM MSWIN4.1");
            Expect(LE.U16(b, 11) == 512 && b[13] == 64 && b[16] == 2 && b[21] == 0xF8, "BPB básico (512 B, 64 spc, 2 FAT, F8)");
            Expect(LE.U32(b, 28) == 8192 && LE.U32(b, 32) == L.TotalSectors && LE.U32(b, 36) == L.FatSectors, "Ocultos/total/FATSz32");
            Expect(LE.U32(b, 44) == 2 && LE.U16(b, 48) == 1 && LE.U16(b, 50) == 6, "RootClus 2, FSInfo 1, copia en 6");
            Expect(b[66] == 0x29 && LE.U32(b, 67) == 0x12345678, "BPB extendido + número de serie");
            Expect(Encoding.ASCII.GetString(b, 71, 11) == "3DS        " && Encoding.ASCII.GetString(b, 82, 8) == "FAT32   ", "Etiqueta y tipo FAT32");
            Expect(b[90] == 0xFA && b[0x5A + 11] == 0xBE && LE.U16(b, 0x5A + 12) == 0x7C00 + 121, "mov si apunta al mensaje (0x7C79)");
            Expect(b[121] == (byte)'\r' && b[121 + 2] == (byte)'E', "Mensaje de arranque en el offset 121");
            Expect(b[118] == 0xF4 && b[119] == 0xEB && b[120] == 0xFD, "Bucle hlt/jmp antes del mensaje");
            Expect(b[510] == 0x55 && b[511] == 0xAA, "Firma 55AA");

            byte[] fi = Fat32Structures.BuildFsInfo(L);
            Expect(LE.U32(fi, 0) == 0x41615252 && LE.U32(fi, 484) == 0x61417272 && fi[510] == 0x55 && fi[511] == 0xAA &&
                   LE.U32(fi, 488) == L.ClusterCount - 1 && LE.U32(fi, 492) == 3, "FSInfo (firmas, libres, siguiente)");

            byte[] mbr = Mbr.Build(512, 8192, 124000000, 0xCAFEBABE);
            Expect(mbr[446] == 0 && mbr[450] == 0x0C && LE.U32(mbr, 454) == 8192 && LE.U32(mbr, 458) == 124000000 &&
                   LE.U32(mbr, 440) == 0xCAFEBABE && mbr[510] == 0x55 && mbr[511] == 0xAA, "MBR: entrada 0x0C, LBA, firma de disco");
            byte[] chs = Mbr.Chs(8192);   // 8192 = 0*16065 + 130*63 + 2 → C0 H130 S3
            Expect(chs[0] == 130 && chs[1] == 3 && chs[2] == 0, "CHS de LBA 8192 = 0/130/3");
            chs = Mbr.Chs(124008191);
            Expect(chs[0] == 0xFE && chs[1] == 0xFF && chs[2] == 0xFF, "CHS > 8 GB = FE FF FF");
        }

        private static void TestLabels()
        {
            string err;
            Expect(Fat32Structures.NormalizeLabel(" 3ds sd ", out err) == "3DS SD" && err == null, "Mayúsculas y recorte");
            Expect(Fat32Structures.NormalizeLabel("", out err) == "" && err == null, "Etiqueta vacía permitida (NO NAME)");
            Fat32Structures.NormalizeLabel("DEMASIADOLARGA", out err); Expect(err != null, "Más de 11 caracteres rechazado");
            Fat32Structures.NormalizeLabel("NIÑO", out err); Expect(err != null, "Caracteres no ASCII rechazados");
            Fat32Structures.NormalizeLabel("A*B", out err); Expect(err != null, "Carácter prohibido rechazado");
        }

        // ---------------------------------------------------------------- imágenes

        private static void TestImages(string dir)
        {
            long[] sizes = { 268435456L, 1977614336L, 31914983424L, 127865454592L, 1023812157440L };
            int[] clusters = { 32768, 32768, 32768, 32768, 32768 };
            for (int i = 0; i < sizes.Length; i++)
            {
                string path = Path.Combine(dir, "img_" + i + ".img");
                try
                {
                    ConsoleHost host = new ConsoleHost();
                    FormatOptions o = new FormatOptions();
                    o.ClusterBytes = clusters[i];
                    o.Label = "3DS";
                    o.CapacityTest = sizes[i] <= 2000000000L;
                    using (ImageFileDevice dev = new ImageFileDevice(path, sizes[i], 512, true))
                    {
                        // Basura previa en la zona de la FAT y en el sector 0 para comprobar que se limpia.
                        byte[] junk = new byte[65536];
                        new Random(i).NextBytes(junk);
                        dev.Write(0, junk, 0, junk.Length);
                        dev.Write(8 * 1024 * 1024, junk, 0, junk.Length);

                        FormatResult r = FormatEngine.Run(dev, o, host);
                        ValidationReport full = Fat32Validator.Validate(dev, true, r.Layout.PartitionStartLba, o.AlignBytes, 0);
                        Expect(full.Ok && full.Warnings.Count == 0 && full.ClusterCount == r.Layout.ClusterCount,
                            Units.Decimal(sizes[i]) + ": imagen válida (FAT completa comparada), " +
                            Units.Count(full.ClusterCount) + " clústeres de " + Units.Cluster(full.ClusterBytes) +
                            (full.Ok ? "" : " → " + string.Join("; ", full.Errors.ToArray())));
                        if (o.CapacityTest) Expect(r.Capacity != null && r.Capacity.Passed, Units.Decimal(sizes[i]) + ": prueba de capacidad superada");

                        byte[] root = BlockIO.ReadSectors(dev, r.Layout.DataOffsetBytes, 512);
                        Expect(Encoding.ASCII.GetString(root, 0, 11) == "3DS        " && root[11] == 0x08,
                            Units.Decimal(sizes[i]) + ": etiqueta en el directorio raíz");
                    }
                }
                finally { try { File.Delete(path); } catch { } }
            }
        }

        private static void TestKeepMode(string dir)
        {
            string path = Path.Combine(dir, "keep.img");
            try
            {
                long size = 7948206080L;
                using (ImageFileDevice dev = new ImageFileDevice(path, size, 512, true))
                {
                    // MBR "de fábrica": partición exFAT (0x07) en LBA 2048 + otra partición después.
                    byte[] mbr = new byte[512];
                    mbr[440] = 0x11;
                    Mbr.SetEntry(mbr, 0, 2048, 10000000, 0x07);
                    Mbr.SetEntry(mbr, 1, 10002048, 1000000, 0x83);
                    mbr[510] = 0x55; mbr[511] = 0xAA;
                    dev.Write(0, mbr, 0, 512);

                    FormatOptions o = new FormatOptions();
                    o.Repartition = false;
                    o.CapacityTest = true; // se ignora en este modo
                    ConsoleHost host = new ConsoleHost();
                    FormatResult r = FormatEngine.Run(dev, o, host);
                    byte[] after = BlockIO.ReadSectors(dev, 0, 512);
                    Expect(r.Layout.PartitionStartLba == 2048 && r.Layout.TotalSectors == 10000000, "Usa la primera partición existente");
                    Expect(after[450] == 0x0C && after[466] == 0x83 && after[440] == 0x11 &&
                           LE.U32(after, 462 + 8) == 10002048, "Tipo cambiado a 0x0C; resto del MBR intacto");
                    Expect(r.Capacity == null, "No ejecuta la prueba de capacidad (no reparticiona)");
                    Expect(r.Layout.DataAligned, "Área de datos alineada aunque la partición empiece en 1 MiB");
                }
            }
            finally { try { File.Delete(path); } catch { } }
        }

        private static void TestGptWipe(string dir)
        {
            string path = Path.Combine(dir, "gpt.img");
            try
            {
                long size = 3965190144L;
                using (ImageFileDevice dev = new ImageFileDevice(path, size, 512, true))
                {
                    byte[] s = new byte[512];
                    Encoding.ASCII.GetBytes("EFI PART", 0, 8, s, 0);
                    dev.Write(512, s, 0, 512);
                    dev.Write(size / 512 * 512 - 512, s, 0, 512);
                    byte[] pmbr = new byte[512];
                    Mbr.SetEntry(pmbr, 0, 1, uint.MaxValue, 0xEE);
                    pmbr[510] = 0x55; pmbr[511] = 0xAA;
                    dev.Write(0, pmbr, 0, 512);

                    FormatOptions o = new FormatOptions();
                    o.CapacityTest = false;
                    FormatEngine.Run(dev, o, new ConsoleHost());
                    byte[] h1 = BlockIO.ReadSectors(dev, 512, 512);
                    byte[] h2 = BlockIO.ReadSectors(dev, size / 512 * 512 - 512, 512);
                    Expect(Encoding.ASCII.GetString(h1, 0, 8) != "EFI PART", "Cabecera GPT primaria eliminada");
                    Expect(Encoding.ASCII.GetString(h2, 0, 8) != "EFI PART", "Cabecera GPT de respaldo eliminada");
                    byte[] m = BlockIO.ReadSectors(dev, 0, 512);
                    Expect(m[450] == 0x0C, "MBR nuevo con FAT32 en lugar de la MBR protectora");
                }
            }
            finally { try { File.Delete(path); } catch { } }
        }

        private static DiskInfo Disk(BusType bus, bool removableMedia)
        {
            DiskInfo d = new DiskInfo();
            d.Bus = bus;
            d.RemovableMedia = removableMedia;
            return d;
        }

        private static void TestDeviceFilter()
        {
            Expect(Disk(BusType.Usb, true).LooksRemovable, "Lector de tarjetas USB: se muestra");
            Expect(Disk(BusType.Sd, false).LooksRemovable, "Lector SD integrado: se muestra");
            Expect(!Disk(BusType.Usb, false).LooksRemovable, "Disco duro externo USB: oculto por defecto");
            Expect(!Disk(BusType.Sata, false).LooksRemovable && !Disk(BusType.Nvme, false).LooksRemovable,
                "Discos internos SATA/NVMe: ocultos por defecto");

            // Sólo consulta los discos de este equipo; no escribe nada.
            int system = 0;
            foreach (DiskInfo d in DiskEnumerator.EnumerateDisks()) if (d.IsSystemDisk) system++;
            Expect(system >= 1, "El disco de Windows de este equipo se identifica y se excluye");
        }

        private static void TestRejections()
        {
            // GPT en modo conservar.
            MemoryDevice gpt = new MemoryDevice(64 * 1024 * 1024);
            byte[] pmbr = new byte[512];
            Mbr.SetEntry(pmbr, 0, 1, 131071, 0xEE);
            pmbr[510] = 0x55; pmbr[511] = 0xAA;
            gpt.Write(0, pmbr, 0, 512);
            FormatOptions keep = new FormatOptions();
            keep.Repartition = false;
            Expect(Throws(delegate { FormatEngine.Run(gpt, keep, new ConsoleHost()); }), "GPT + conservar partición: rechazado");
            Expect(gpt.Data[512] == 0 && gpt.Data[0x1C2] == 0xEE, "…y sin escribir nada en el disco");

            // Superfloppy (sistema de archivos sin tabla de particiones).
            MemoryDevice sf = new MemoryDevice(64 * 1024 * 1024);
            byte[] vbr = new byte[512];
            vbr[0] = 0xEB; vbr[1] = 0x76; vbr[2] = 0x90;
            Encoding.ASCII.GetBytes("EXFAT   ", 0, 8, vbr, 3);
            vbr[510] = 0x55; vbr[511] = 0xAA;
            sf.Write(0, vbr, 0, 512);
            Expect(Throws(delegate { FormatEngine.Run(sf, keep, new ConsoleHost()); }), "Superfloppy exFAT + conservar: rechazado");

            // Tarjeta vacía (sin MBR) en modo conservar.
            MemoryDevice blank = new MemoryDevice(64 * 1024 * 1024);
            Expect(Throws(delegate { FormatEngine.Run(blank, keep, new ConsoleHost()); }), "Tarjeta sin MBR + conservar: rechazado");
        }

        private static bool Throws(Action a)
        {
            try { a(); return false; }
            catch (InvalidOperationException) { return true; }
        }

        // ---------------------------------------------------------------- capacidad

        private static void TestCapacity()
        {
            ConsoleHost host = new ConsoleHost();
            MemoryDevice good = new MemoryDevice(256 * 1024 * 1024);
            CapacityTestResult r = CapacityTest.Run(good, host);
            Expect(r.Passed && r.Blocks > 500, "Tarjeta auténtica de 256 MB: superada (" + r.Blocks + " bloques)");

            // Falsa con "vuelta" de direcciones: 64 MB reales anunciados como 1 GB.
            FakeCard wrap = new FakeCard(new MemoryDevice(64 * 1024 * 1024), 1024L * 1024 * 1024, true);
            r = CapacityTest.Run(wrap, host);
            Expect(!r.Passed && r.Overwritten > 0, "Falsa (vuelta de direcciones, 64 MB → 1 GB): detectada, " + r.Failed + " fallos");

            // Falsa no potencia de dos (96 MB reales → 1 GB).
            FakeCard wrap2 = new FakeCard(new MemoryDevice(96 * 1024 * 1024), 1024L * 1024 * 1024, true);
            r = CapacityTest.Run(wrap2, host);
            Expect(!r.Passed, "Falsa (vuelta, 96 MB → 1 GB): detectada, " + r.Failed + " fallos");

            // Falsa que descarta lo que excede su memoria real.
            FakeCard drop = new FakeCard(new MemoryDevice(128 * 1024 * 1024), 1024L * 1024 * 1024, false);
            r = CapacityTest.Run(drop, host);
            Expect(!r.Passed && r.FirstBadOffset >= 128L * 1024 * 1024 - 4096 && r.FirstBadOffset <= 140L * 1024 * 1024,
                "Falsa (descarte, 128 MB → 1 GB): detectada; primer fallo en " + Units.Binary(r.FirstBadOffset));

            // El motor pregunta al usuario y respeta un "No".
            ConsoleHost no = new ConsoleHost();
            FakeCard wrap3 = new FakeCard(new MemoryDevice(64 * 1024 * 1024), 512L * 1024 * 1024, true);
            FormatOptions o = new FormatOptions();
            bool aborted = false;
            try { FormatEngine.Run(wrap3, o, no); } catch (UserAbortException) { aborted = true; }
            Expect(aborted && no.Questions == 1, "Con tarjeta falsa el usuario puede abortar el formateo");

            // …o continuar bajo su responsabilidad: el formateo termina y es válido.
            ConsoleHost yes = new ConsoleHost();
            yes.AnswerYes = true;
            yes.Verbose = verbose;
            MemoryDevice real = new MemoryDevice(96 * 1024 * 1024);
            FakeCard wrap4 = new FakeCard(real, 96L * 1024 * 1024, false); // misma capacidad: se comporta como auténtica
            FormatResult fr = FormatEngine.Run(wrap4, o, yes);
            Expect(fr.Report.Ok && yes.Questions == 0, "Tarjeta auténtica de 96 MB: formateo completo sin preguntas");
        }

        private static bool verbose;
    }
}
