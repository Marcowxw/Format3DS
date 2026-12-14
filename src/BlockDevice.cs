// Format3DS - BlockDevice.cs: acceso a bloques sobre disco físico o imagen de archivo.

using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Format3DS
{
    /// <summary>Dispositivo direccionable por bytes; offsets y longitudes deben ser múltiplos del sector.</summary>
    internal interface IBlockDevice : IDisposable
    {
        long Size { get; }
        int SectorSize { get; }
        void Write(long offset, byte[] buffer, int index, int count);
        void Read(long offset, byte[] buffer, int index, int count);
        void Flush();
    }

    internal static class BlockIO
    {
        public const int ChunkSize = 4 * 1024 * 1024;
        private static byte[] zeroChunk;

        private static byte[] Zeros
        {
            get
            {
                if (zeroChunk == null) zeroChunk = new byte[ChunkSize];
                return zeroChunk;
            }
        }

        public static void CheckAligned(IBlockDevice dev, long offset, int count)
        {
            if (offset < 0 || count < 0 || offset % dev.SectorSize != 0 || count % dev.SectorSize != 0)
                throw new ArgumentException("E/S no alineada a sector (offset " + offset + ", tamaño " + count + ")");
            if (offset + count > dev.Size)
                throw new ArgumentException("E/S fuera de los límites del dispositivo (offset " + offset + ")");
        }

        /// <summary>
        /// Escribe ceros en [offset, offset+length). progress(bytesHechos) devuelve false para detener.
        /// Devuelve los bytes escritos.
        /// </summary>
        public static long ZeroFill(IBlockDevice dev, long offset, long length, Func<long, bool> progress)
        {
            long done = 0;
            byte[] z = Zeros;
            while (done < length)
            {
                int n = (int)Math.Min(z.Length, length - done);
                dev.Write(offset + done, z, 0, n);
                done += n;
                if (progress != null && !progress(done)) break;
            }
            return done;
        }

        public static byte[] ReadSectors(IBlockDevice dev, long offset, int count)
        {
            byte[] b = new byte[count];
            dev.Read(offset, b, 0, count);
            return b;
        }
    }

    /// <summary>Disco físico (\\.\PhysicalDriveN) con E/S sin caché, write-through y búfer alineado.</summary>
    internal sealed class PhysicalDiskDevice : IBlockDevice
    {
        private readonly SafeFileHandle handle;
        private IntPtr aligned;
        private readonly int alignedSize = BlockIO.ChunkSize;
        private readonly long size;
        private readonly int sectorSize;
        public readonly int Number;

        public long Size { get { return size; } }
        public int SectorSize { get { return sectorSize; } }
        public SafeFileHandle Handle { get { return handle; } }

        public PhysicalDiskDevice(int number)
        {
            Number = number;
            handle = Native.CreateFileW(@"\\.\PhysicalDrive" + number,
                Native.GENERIC_READ | Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FILE_FLAG_NO_BUFFERING | Native.FILE_FLAG_WRITE_THROUGH, IntPtr.Zero);
            if (handle.IsInvalid) throw Native.Error("No se pudo abrir el disco físico " + number);

            int err;
            byte[] geo = Native.Ioctl(handle, Native.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 256, out err);
            if (geo == null)
            {
                handle.Dispose();
                throw Native.Error("No se pudo leer la geometría del disco " + number, err);
            }
            sectorSize = (int)LE.U32(geo, 20);
            size = LE.I64(geo, 24);

            aligned = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)alignedSize, Native.MEM_COMMIT | Native.MEM_RESERVE,
                Native.PAGE_READWRITE);
            if (aligned == IntPtr.Zero)
            {
                handle.Dispose();
                throw Native.Error("No se pudo reservar memoria alineada");
            }
        }

        public void Write(long offset, byte[] buffer, int index, int count)
        {
            BlockIO.CheckAligned(this, offset, count);
            int done = 0;
            while (done < count)
            {
                int n = Math.Min(alignedSize, count - done);
                Marshal.Copy(buffer, index + done, aligned, n);
                Transfer(offset + done, n, true);
                done += n;
            }
        }

        public void Read(long offset, byte[] buffer, int index, int count)
        {
            BlockIO.CheckAligned(this, offset, count);
            int done = 0;
            while (done < count)
            {
                int n = Math.Min(alignedSize, count - done);
                Transfer(offset + done, n, false);
                Marshal.Copy(aligned, buffer, index + done, n);
                done += n;
            }
        }

        /// <summary>Una transferencia con hasta 3 reintentos (los lectores USB a veces fallan de forma transitoria).</summary>
        private void Transfer(long offset, int n, bool write)
        {
            int lastError = 0;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(250 * attempt);
                long pos;
                if (!Native.SetFilePointerEx(handle, offset, out pos, Native.FILE_BEGIN))
                {
                    lastError = Marshal.GetLastWin32Error();
                    continue;
                }
                uint transferred;
                bool ok = write
                    ? Native.WriteFile(handle, aligned, (uint)n, out transferred, IntPtr.Zero)
                    : Native.ReadFile(handle, aligned, (uint)n, out transferred, IntPtr.Zero);
                if (ok && transferred == n) return;
                lastError = ok ? 0 : Marshal.GetLastWin32Error();
                // Acceso denegado no es transitorio: un volumen montado protege esos sectores.
                if (lastError == Native.ERROR_ACCESS_DENIED) break;
            }
            string what = (write ? "Error de escritura" : "Error de lectura") + " en el offset " + offset +
                          " (" + Units.Binary(offset) + ")";
            if (lastError == 0) throw new IOException(what + ": transferencia incompleta");
            throw Native.Error(what, lastError);
        }

        public void Flush()
        {
            if (!Native.FlushFileBuffers(handle)) throw Native.Error("No se pudieron vaciar los búferes del disco");
        }

        /// <summary>Pide a Windows que vuelva a leer la tabla de particiones.</summary>
        public bool UpdateProperties()
        {
            return Native.IoctlNoData(handle, Native.IOCTL_DISK_UPDATE_PROPERTIES);
        }

        public void Dispose()
        {
            if (aligned != IntPtr.Zero)
            {
                Native.VirtualFree(aligned, UIntPtr.Zero, Native.MEM_RELEASE);
                aligned = IntPtr.Zero;
            }
            handle.Dispose();
        }
    }

    /// <summary>Imagen de disco en un archivo (disperso). Se usa en las pruebas automáticas.</summary>
    internal sealed class ImageFileDevice : IBlockDevice
    {
        private readonly FileStream fs;
        private readonly long size;
        private readonly int sectorSize;

        public long Size { get { return size; } }
        public int SectorSize { get { return sectorSize; } }

        public ImageFileDevice(string path, long size, int sectorSize, bool create)
        {
            this.size = size;
            this.sectorSize = sectorSize;
            fs = new FileStream(path, create ? FileMode.Create : FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (create)
            {
                uint returned;
                Native.DeviceIoControl(fs.SafeFileHandle, Native.FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0,
                    out returned, IntPtr.Zero);
                fs.SetLength(size);
            }
        }

        public void Write(long offset, byte[] buffer, int index, int count)
        {
            BlockIO.CheckAligned(this, offset, count);
            fs.Position = offset;
            fs.Write(buffer, index, count);
        }

        public void Read(long offset, byte[] buffer, int index, int count)
        {
            BlockIO.CheckAligned(this, offset, count);
            fs.Position = offset;
            int done = 0;
            while (done < count)
            {
                int n = fs.Read(buffer, index + done, count - done);
                if (n <= 0) throw new IOException("Lectura más allá del final de la imagen");
                done += n;
            }
        }

        public void Flush() { fs.Flush(true); }
        public void Dispose() { fs.Dispose(); }
    }
}
