// Format3DS - DiskInfo.cs: enumeración de discos físicos, particiones y volúmenes.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Format3DS
{
    internal enum BusType
    {
        Unknown = 0, Scsi = 1, Atapi = 2, Ata = 3, Ieee1394 = 4, Ssa = 5, Fibre = 6, Usb = 7, Raid = 8,
        iScsi = 9, Sas = 10, Sata = 11, Sd = 12, Mmc = 13, Virtual = 14, FileBackedVirtual = 15,
        Spaces = 16, Nvme = 17, Scm = 18, Ufs = 19
    }

    internal enum PartitionStyle { Mbr = 0, Gpt = 1, Raw = 2, Unknown = 99 }

    internal sealed class PartitionInfo
    {
        public int Number;
        public long Offset;
        public long Length;
        public byte MbrType;
        public Guid GptType;
    }

    internal sealed class VolumeInfo
    {
        public string GuidPath;                 // \\?\Volume{...}\  (con barra final)
        public List<string> MountPoints = new List<string>();
        public string Label = "";
        public string FileSystem = "";
        public int DiskNumber = -1;
        public List<int> AllDiskNumbers = new List<int>();  // más de uno en volúmenes distribuidos/reflejados
        public long Offset;
        public long Length;
        public bool SpansMultipleDisks;

        public string DevicePath { get { return GuidPath.TrimEnd('\\'); } }

        public string Letters
        {
            get
            {
                List<string> l = new List<string>();
                foreach (string m in MountPoints)
                    if (m.Length == 3 && m[1] == ':') l.Add(m.Substring(0, 2));
                return string.Join(" ", l.ToArray());
            }
        }
    }

    internal sealed class DiskInfo
    {
        public int Number;
        public string Vendor = "";
        public string Product = "";
        public string Serial = "";
        public BusType Bus;
        public bool RemovableMedia;
        public long Size;
        public int BytesPerSector;
        public PartitionStyle Style = PartitionStyle.Unknown;
        public List<PartitionInfo> Partitions = new List<PartitionInfo>();
        public List<VolumeInfo> Volumes = new List<VolumeInfo>();
        public bool IsSystemDisk;
        public bool HostsThisProgram;       // Format3DS se está ejecutando desde este disco

        public string Model
        {
            get
            {
                string s = (Vendor + " " + Product).Trim();
                return s.Length == 0 ? "Dispositivo desconocido" : s;
            }
        }

        /// <summary>
        /// Medios extraíbles y lectores SD: candidatos naturales para una microSD. El bus USB por sí solo no basta:
        /// los discos duros externos también son USB, pero se declaran como medio fijo (RemovableMedia = false).
        /// </summary>
        public bool LooksRemovable
        {
            get { return RemovableMedia || Bus == BusType.Sd || Bus == BusType.Mmc; }
        }

        public string Letters
        {
            get
            {
                List<string> l = new List<string>();
                foreach (VolumeInfo v in Volumes) { string s = v.Letters; if (s.Length > 0) l.Add(s); }
                return string.Join(" ", l.ToArray());
            }
        }

        public string BusName
        {
            get
            {
                switch (Bus)
                {
                    case BusType.Usb: return "USB";
                    case BusType.Sd: return "SD";
                    case BusType.Mmc: return "MMC";
                    case BusType.Sata: return "SATA";
                    case BusType.Nvme: return "NVMe";
                    case BusType.Ata: return "ATA";
                    case BusType.Scsi: return "SCSI";
                    case BusType.Sas: return "SAS";
                    case BusType.Virtual:
                    case BusType.FileBackedVirtual: return "Virtual";
                    default: return Bus.ToString();
                }
            }
        }

        /// <summary>Huella para comprobar que el disco no ha cambiado entre la selección y el formateo.</summary>
        public string Fingerprint
        {
            get { return Number + "|" + Size + "|" + Vendor + "|" + Product + "|" + Serial + "|" + BytesPerSector; }
        }

        public string DisplayName
        {
            get
            {
                string letters = Letters;
                return string.Format(CultureInfo.CurrentCulture, "Disco {0}{1} — {2} — {3} ({4})",
                    Number, letters.Length > 0 ? "  [" + letters + "]" : "", Model, Units.Decimal(Size), BusName);
            }
        }

        public override string ToString() { return DisplayName; }
    }

    internal static class Units
    {
        public static string Decimal(long bytes)
        {
            double v = bytes;
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (v >= 1000 && i < u.Length - 1) { v /= 1000; i++; }
            return v.ToString(i == 0 ? "0" : (v >= 100 ? "0" : "0.0"), CultureInfo.CurrentCulture) + " " + u[i];
        }

        public static string Binary(long bytes)
        {
            double v = bytes;
            string[] u = { "B", "KiB", "MiB", "GiB", "TiB" };
            int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return v.ToString(i == 0 ? "0" : "0.00", CultureInfo.CurrentCulture) + " " + u[i];
        }

        public static string Cluster(int bytes)
        {
            return bytes >= 1024 ? (bytes / 1024) + " KB" : bytes + " bytes";
        }

        public static string Count(long n) { return n.ToString("N0", CultureInfo.CurrentCulture); }
    }

    internal static class DiskEnumerator
    {
        public const int MaxDisks = 64;

        public static List<DiskInfo> EnumerateDisks()
        {
            List<VolumeInfo> volumes = EnumerateVolumes();
            HashSet<int> systemDisks = GetSystemDiskNumbers(volumes);
            HashSet<int> programDisks = DiskNumbersOf(volumes, new[] { AppDomain.CurrentDomain.BaseDirectory });
            List<DiskInfo> result = new List<DiskInfo>();
            for (int i = 0; i < MaxDisks; i++)
            {
                DiskInfo d = QueryDisk(i);
                if (d == null) continue;
                foreach (VolumeInfo v in volumes)
                    if (v.DiskNumber == i) d.Volumes.Add(v);
                d.Volumes.Sort(delegate(VolumeInfo a, VolumeInfo b) { return a.Offset.CompareTo(b.Offset); });
                d.IsSystemDisk = systemDisks.Contains(i);
                d.HostsThisProgram = programDisks.Contains(i);
                result.Add(d);
            }
            return result;
        }

        /// <summary>Consulta un disco físico. Devuelve null si no existe o no tiene medio insertado.</summary>
        public static DiskInfo QueryDisk(int number)
        {
            using (SafeFileHandle h = Native.OpenQuery(@"\\.\PhysicalDrive" + number))
            {
                if (h.IsInvalid) return null;
                int err;
                DiskInfo d = new DiskInfo();
                d.Number = number;

                // Descriptor del dispositivo: fabricante, modelo, bus, extraíble.
                byte[] query = new byte[12]; // STORAGE_PROPERTY_QUERY { StorageDeviceProperty, PropertyStandardQuery }
                // STORAGE_DEVICE_DESCRIPTOR: Version(0) Size(4) DeviceType(8) Modifier(9) RemovableMedia(10)
                // CommandQueueing(11) VendorIdOffset(12) ProductIdOffset(16) RevisionOffset(20)
                // SerialNumberOffset(24) BusType(28) RawPropertiesLength(32)
                byte[] desc = Native.Ioctl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, query, 1024, out err);
                if (desc != null && desc.Length >= 36)
                {
                    d.RemovableMedia = desc[10] != 0;
                    d.Vendor = LE.Ansi(desc, (int)LE.U32(desc, 12));
                    d.Product = LE.Ansi(desc, (int)LE.U32(desc, 16));
                    d.Serial = LE.Ansi(desc, (int)LE.U32(desc, 24));
                    d.Bus = (BusType)LE.U32(desc, 28);
                }

                // Geometría: tamaño de sector y tamaño total. Falla si no hay tarjeta en el lector.
                byte[] geo = Native.Ioctl(h, Native.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 256, out err);
                if (geo == null || geo.Length < 32) return null;
                int mediaType = (int)LE.U32(geo, 8);
                if (mediaType == 11) d.RemovableMedia = true; // RemovableMedia
                d.BytesPerSector = (int)LE.U32(geo, 20);
                d.Size = LE.I64(geo, 24);
                if (d.Size <= 0 || d.BytesPerSector <= 0) return null;

                ReadLayout(h, d);
                return d;
            }
        }

        private static void ReadLayout(SafeFileHandle h, DiskInfo d)
        {
            int err;
            byte[] lay = Native.Ioctl(h, Native.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, null, 48 + 144 * 256, out err);
            if (lay == null || lay.Length < 48) { d.Style = PartitionStyle.Unknown; return; }
            d.Style = (PartitionStyle)LE.U32(lay, 0);
            int count = (int)LE.U32(lay, 4);
            for (int i = 0; i < count; i++)
            {
                int o = 48 + i * 144;
                if (o + 144 > lay.Length) break;
                PartitionInfo p = new PartitionInfo();
                p.Offset = LE.I64(lay, o + 8);
                p.Length = LE.I64(lay, o + 16);
                p.Number = (int)LE.U32(lay, o + 24);
                int style = (int)LE.U32(lay, o);
                if (style == 0) p.MbrType = lay[o + 32];
                else if (style == 1)
                {
                    byte[] g = new byte[16];
                    Buffer.BlockCopy(lay, o + 32, g, 0, 16);
                    p.GptType = new Guid(g);
                }
                if (p.Length == 0) continue;
                if (style == 0 && p.MbrType == 0) continue;
                d.Partitions.Add(p);
            }
        }

        public static List<VolumeInfo> EnumerateVolumes()
        {
            List<VolumeInfo> list = new List<VolumeInfo>();
            StringBuilder sb = new StringBuilder(1024);
            IntPtr find = Native.FindFirstVolumeW(sb, (uint)sb.Capacity);
            if (find == IntPtr.Zero || find == new IntPtr(-1)) return list;
            try
            {
                do
                {
                    string name = sb.ToString();
                    VolumeInfo v = QueryVolume(name);
                    if (v != null) list.Add(v);
                    sb.Length = 0;
                } while (Native.FindNextVolumeW(find, sb, (uint)sb.Capacity));
            }
            finally { Native.FindVolumeClose(find); }
            return list;
        }

        private static VolumeInfo QueryVolume(string guidPath)
        {
            if (!guidPath.EndsWith("\\")) guidPath += "\\";
            VolumeInfo v = new VolumeInfo();
            v.GuidPath = guidPath;

            using (SafeFileHandle h = Native.OpenQuery(v.DevicePath))
            {
                if (h.IsInvalid) return null;
                int err;
                byte[] ext = Native.Ioctl(h, Native.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 8 + 24 * 32, out err);
                if (ext == null || ext.Length < 32) return null; // CD-ROM, volúmenes sin disco, etc.
                int n = (int)LE.U32(ext, 0);
                if (n < 1) return null;
                v.DiskNumber = (int)LE.U32(ext, 8);
                v.Offset = LE.I64(ext, 16);
                v.Length = LE.I64(ext, 24);
                v.SpansMultipleDisks = n > 1;
                for (int i = 0; i < n && 8 + i * 24 + 24 <= ext.Length; i++)
                    v.AllDiskNumbers.Add((int)LE.U32(ext, 8 + i * 24));
            }

            char[] buf = new char[4096];
            uint needed;
            if (Native.GetVolumePathNamesForVolumeNameW(guidPath, buf, (uint)buf.Length, out needed))
            {
                int start = 0;
                for (int i = 0; i < buf.Length; i++)
                {
                    if (buf[i] != '\0') continue;
                    if (i == start) break;
                    v.MountPoints.Add(new string(buf, start, i - start));
                    start = i + 1;
                }
            }

            StringBuilder label = new StringBuilder(261), fs = new StringBuilder(261);
            uint serial, maxComp, flags;
            if (Native.GetVolumeInformationW(guidPath, label, (uint)label.Capacity, out serial, out maxComp, out flags,
                fs, (uint)fs.Capacity))
            {
                v.Label = label.ToString();
                v.FileSystem = fs.ToString();
            }
            else v.FileSystem = "RAW";
            return v;
        }

        /// <summary>Discos que contienen Windows o el volumen de arranque: nunca se muestran.</summary>
        private static HashSet<int> GetSystemDiskNumbers(List<VolumeInfo> volumes)
        {
            HashSet<int> set = DiskNumbersOf(volumes, new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.SystemDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            });
            // Si no se sabe cuál es el disco de Windows, es más seguro no ofrecer ninguno.
            if (set.Count == 0)
                throw new InvalidOperationException("No se pudo identificar el disco de Windows; por seguridad no se muestra ningún disco.");
            // Volúmenes repartidos entre varios discos (dinámicos/Storage Spaces): se excluyen todos sus discos.
            foreach (VolumeInfo v in volumes)
                if (v.SpansMultipleDisks) set.UnionWith(v.AllDiskNumbers);
            return set;
        }

        /// <summary>Números de disco que contienen las rutas indicadas.</summary>
        private static HashSet<int> DiskNumbersOf(List<VolumeInfo> volumes, string[] paths)
        {
            HashSet<int> set = new HashSet<int>();
            foreach (string p in paths)
            {
                if (string.IsNullOrEmpty(p)) continue;
                StringBuilder root = new StringBuilder(1024);
                if (!Native.GetVolumePathNameW(p, root, (uint)root.Capacity)) continue;
                StringBuilder guid = new StringBuilder(1024);
                if (!Native.GetVolumeNameForVolumeMountPointW(root.ToString(), guid, (uint)guid.Capacity)) continue;
                string g = guid.ToString();
                foreach (VolumeInfo v in volumes)
                    if (string.Equals(v.GuidPath, g, StringComparison.OrdinalIgnoreCase)) set.UnionWith(v.AllDiskNumbers);
            }
            return set;
        }

        public static string DescribePartitionType(PartitionInfo p, PartitionStyle style)
        {
            if (style == PartitionStyle.Gpt) return "GPT";
            switch (p.MbrType)
            {
                case 0x01: return "FAT12";
                case 0x04: case 0x06: case 0x0E: return "FAT16";
                case 0x0B: return "FAT32 (CHS)";
                case 0x0C: return "FAT32 (LBA)";
                case 0x07: return "NTFS/exFAT";
                case 0x05: case 0x0F: return "Extendida";
                case 0x83: return "Linux";
                case 0xEE: return "GPT protectora";
                default: return "0x" + p.MbrType.ToString("X2");
            }
        }
    }
}
