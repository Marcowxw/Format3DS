// Format3DS - FormatJob.cs: orquestación en Windows (bloqueo de volúmenes, disco físico, remontaje).

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Format3DS
{
    /// <summary>Bloquea y desmonta todos los volúmenes de un disco mientras se escribe en él.</summary>
    internal sealed class VolumeLocks : IDisposable
    {
        private readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();

        public static VolumeLocks Acquire(IList<VolumeInfo> volumes, IJobHost host)
        {
            VolumeLocks locks = new VolumeLocks();
            try
            {
                foreach (VolumeInfo v in volumes) locks.LockOne(v, host);
            }
            catch
            {
                locks.Dispose();
                throw;
            }
            return locks;
        }

        private void LockOne(VolumeInfo v, IJobHost host)
        {
            string name = v.Letters.Length > 0 ? v.Letters : v.GuidPath;
            SafeFileHandle h = Native.CreateFileW(v.DevicePath, Native.GENERIC_READ | Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) throw Native.Error("No se pudo abrir el volumen " + name);

            bool locked = TryLock(h, 20);
            if (!locked)
            {
                host.Log("El volumen " + name + " está en uso; forzando el desmontaje…");
                Native.IoctlNoData(h, Native.FSCTL_DISMOUNT_VOLUME);
                locked = TryLock(h, 30);
            }
            if (!locked)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new IOException("No se pudo bloquear el volumen " + name + " (código " + err + "). " +
                    "Cierra el Explorador y cualquier programa que esté usando la tarjeta e inténtalo de nuevo.");
            }
            if (!Native.IoctlNoData(h, Native.FSCTL_DISMOUNT_VOLUME))
                host.Log("AVISO: no se pudo desmontar " + name + " (código " + Marshal.GetLastWin32Error() + ").");
            handles.Add(h);
            host.Log("Volumen " + name + " (" + (v.FileSystem.Length > 0 ? v.FileSystem : "RAW") + ") bloqueado y desmontado.");
        }

        private static bool TryLock(SafeFileHandle h, int attempts)
        {
            for (int i = 0; i < attempts; i++)
            {
                if (Native.IoctlNoData(h, Native.FSCTL_LOCK_VOLUME)) return true;
                Thread.Sleep(100);
            }
            return false;
        }

        public void Dispose()
        {
            foreach (SafeFileHandle h in handles)
            {
                Native.IoctlNoData(h, Native.FSCTL_UNLOCK_VOLUME);
                h.Dispose();
            }
            handles.Clear();
        }
    }

    internal static class FormatJob
    {
        public static FormatResult Execute(DiskInfo selected, FormatOptions opt, IJobHost host)
        {
            host.Progress("Comprobando el dispositivo", -1, null);
            DiskInfo disk = null;
            foreach (DiskInfo d in DiskEnumerator.EnumerateDisks())
                if (d.Number == selected.Number) disk = d;
            if (disk == null || disk.Fingerprint != selected.Fingerprint)
                throw new InvalidOperationException("El dispositivo seleccionado ya no está o ha cambiado " +
                    "(¿se cambió la tarjeta?). Actualiza la lista y vuelve a seleccionarlo.");
            if (disk.IsSystemDisk)
                throw new InvalidOperationException("Por seguridad no se permite formatear el disco del sistema.");
            if (disk.HostsThisProgram)
                throw new InvalidOperationException("Format3DS se está ejecutando desde esta tarjeta; ejecútalo desde otro disco.");
            if (disk.BytesPerSector != 512)
                throw new InvalidOperationException("El lector informa sectores de " + disk.BytesPerSector +
                    " bytes; la 3DS necesita 512. Usa otro lector de tarjetas.");

            host.Log("Dispositivo: disco " + disk.Number + " — " + disk.Model + " — " + Units.Decimal(disk.Size) +
                     " (" + Units.Count(disk.Size) + " bytes), bus " + disk.BusName + ".");

            FormatResult result;
            // Evita que el equipo entre en suspensión durante operaciones largas.
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED);
            try
            {
                using (VolumeLocks locks = VolumeLocks.Acquire(disk.Volumes, host))
                using (PhysicalDiskDevice dev = new PhysicalDiskDevice(disk.Number))
                {
                    if (dev.Size != disk.Size)
                        throw new InvalidOperationException("El tamaño del disco cambió durante la operación.");
                    try
                    {
                        result = FormatEngine.Run(dev, opt, host);
                    }
                    finally
                    {
                        // Pase lo que pase, Windows debe releer la tabla de particiones.
                        if (!dev.UpdateProperties())
                            host.Log("AVISO: Windows no pudo releer la tabla de particiones (código " +
                                     Marshal.GetLastWin32Error() + ").");
                    }
                }
            }
            finally
            {
                Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            }

            // Montaje y comprobación final con el propio controlador FAT de Windows.
            VolumeInfo vol = WaitForVolume(disk.Number, result.Layout.PartitionOffsetBytes, host);
            if (vol == null)
            {
                host.Log("AVISO: Windows aún no ha montado el volumen. Si no aparece, extrae y vuelve a insertar la tarjeta.");
                return result;
            }
            string root = vol.MountPoints.Count > 0 ? vol.MountPoints[0] : vol.GuidPath;
            if (vol.Letters.Length > 0) result.DriveRoot = root;
            CheckWithWindows(root, vol, result, host);
            return result;
        }

        private static VolumeInfo WaitForVolume(int diskNumber, long offset, IJobHost host)
        {
            host.Progress("Esperando a que Windows monte el volumen", -1, null);
            DateTime start = DateTime.UtcNow;
            bool triedLetter = false;
            VolumeInfo last = null;
            while ((DateTime.UtcNow - start).TotalSeconds < 30)
            {
                Thread.Sleep(500);
                last = null;
                foreach (VolumeInfo v in DiskEnumerator.EnumerateVolumes())
                    if (v.DiskNumber == diskNumber && v.Offset == offset) last = v;
                if (last == null) continue;
                if (last.FileSystem != "FAT32") continue;
                if (last.Letters.Length > 0) return last;
                if (!triedLetter && (DateTime.UtcNow - start).TotalSeconds > 4)
                {
                    triedLetter = true;
                    string letter = FreeDriveLetter();
                    if (letter != null && Native.SetVolumeMountPointW(letter, last.GuidPath))
                        host.Log("Letra de unidad " + letter.Substring(0, 2) + " asignada al volumen.");
                    else
                        host.Log("AVISO: no se pudo asignar letra de unidad (código " + Marshal.GetLastWin32Error() + ").");
                }
            }
            return last;
        }

        private static string FreeDriveLetter()
        {
            uint used = Native.GetLogicalDrives();
            for (int i = 3; i < 26; i++) // D..Z
                if ((used & (1u << i)) == 0) return (char)('A' + i) + ":\\";
            return null;
        }

        private static void CheckWithWindows(string root, VolumeInfo vol, FormatResult result, IJobHost host)
        {
            uint spc, bps, free, total;
            if (!Native.GetDiskFreeSpaceW(root, out spc, out bps, out free, out total))
            {
                host.Log("AVISO: no se pudo consultar el volumen montado (código " + Marshal.GetLastWin32Error() + ").");
                return;
            }
            int cluster = (int)(spc * bps);
            host.Log("Windows reconoce el volumen " + (vol.Letters.Length > 0 ? vol.Letters : "") + " como " + vol.FileSystem +
                     ": clúster de " + Units.Cluster(cluster) + ", " + Units.Count(total) + " clústeres, " +
                     Units.Binary((long)free * cluster) + " libres.");
            if (vol.FileSystem != "FAT32" || cluster != result.Layout.ClusterBytes)
                throw new InvalidOperationException("Windows interpreta el volumen de forma distinta a lo escrito " +
                    "(sistema " + vol.FileSystem + ", clúster de " + cluster + " bytes).");
            if (total != result.Layout.ClusterCount)
                host.Log("AVISO: Windows informa " + Units.Count(total) + " clústeres y se escribieron " +
                         Units.Count(result.Layout.ClusterCount) + ".");
        }
    }
}
