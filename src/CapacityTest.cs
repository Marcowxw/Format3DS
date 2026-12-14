// Format3DS - CapacityTest.cs: prueba rápida de capacidad real para detectar microSD falsificadas.
//
// Las tarjetas falsas anuncian más capacidad de la que tienen. Al escribir más allá de su memoria real,
// o bien descartan los datos, o bien "dan la vuelta" y sobrescriben el principio de la tarjeta.
// La prueba escribe bloques únicos (con su propio offset y un identificador aleatorio de la ejecución)
// repartidos por toda la superficie —incluidas todas las potencias de dos, donde suelen dar la vuelta—
// y después los relee todos. Cualquier bloque perdido o sobrescrito delata la falsificación.

using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Format3DS
{
    internal sealed class CapacityTestResult
    {
        public int Blocks;
        public int Failed;
        public int Overwritten;             // bloques que contienen datos de otro offset (direcciones que "dan la vuelta")
        public long FirstBadOffset = -1;
        public long LastGoodOffset = -1;
        public bool Cancelled;
        public bool Passed { get { return !Cancelled && Failed == 0; } }
    }

    internal static class CapacityTest
    {
        private const ulong Magic = 0x5453455433445346UL; // "FSD3TEST"

        public static List<long> SamplePositions(long size, int block, int evenSamples, int randomSamples, Random rnd)
        {
            SortedSet<long> set = new SortedSet<long>();
            long max = (size / block - 1) * block;
            if (max < 0) return new List<long>();

            for (int i = 0; i < evenSamples; i++)
                set.Add((long)((double)max * i / Math.Max(1, evenSamples - 1)) / block * block);
            for (long p = 1L << 20; p <= max; p <<= 1)
            {
                set.Add(p);
                set.Add(p - block);
            }
            for (int i = 0; i < randomSamples; i++)
            {
                long r = (long)(rnd.NextDouble() * max) / block * block;
                set.Add(r);
            }
            set.Add(0);
            set.Add(max);
            return new List<long>(set);
        }

        public static CapacityTestResult Run(IBlockDevice dev, IJobHost host)
        {
            int block = Math.Max(4096, dev.SectorSize);
            byte[] nonceBytes = new byte[8];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(nonceBytes);
            ulong nonce = BitConverter.ToUInt64(nonceBytes, 0);
            List<long> positions = SamplePositions(dev.Size, block, 640, 256, new Random((int)nonce));

            CapacityTestResult res = new CapacityTestResult();
            res.Blocks = positions.Count;
            byte[] buf = new byte[block];
            byte[] got = new byte[block];

            host.Log("Prueba de capacidad: " + positions.Count + " bloques de " + block / 1024 + " KB repartidos por " +
                     Units.Decimal(dev.Size) + ".");

            // Fase 1: escritura en orden ascendente (lo que "dé la vuelta" pisará bloques ya escritos).
            for (int i = 0; i < positions.Count; i++)
            {
                if (host.CancelRequested) { res.Cancelled = true; return res; }
                Fill(buf, positions[i], nonce);
                dev.Write(positions[i], buf, 0, block);
                if ((i & 15) == 0) host.Progress("Prueba de capacidad: escribiendo", 0.5 * i / positions.Count, null);
            }
            dev.Flush();

            // Fase 2: lectura y verificación.
            for (int i = 0; i < positions.Count; i++)
            {
                if (host.CancelRequested) { res.Cancelled = true; return res; }
                long pos = positions[i];
                dev.Read(pos, got, 0, block);
                Fill(buf, pos, nonce);
                if (Equal(buf, got))
                {
                    res.LastGoodOffset = pos;
                }
                else
                {
                    res.Failed++;
                    if (res.FirstBadOffset < 0) res.FirstBadOffset = pos;
                    if (BitConverter.ToUInt64(got, 0) == Magic && BitConverter.ToUInt64(got, 8) == nonce)
                        res.Overwritten++;
                }
                if ((i & 15) == 0) host.Progress("Prueba de capacidad: verificando", 0.5 + 0.5 * i / positions.Count, null);
            }
            return res;
        }

        /// <summary>Contenido determinista y único para cada (offset, ejecución).</summary>
        private static void Fill(byte[] b, long offset, ulong nonce)
        {
            Array.Copy(BitConverter.GetBytes(Magic), 0, b, 0, 8);
            Array.Copy(BitConverter.GetBytes(nonce), 0, b, 8, 8);
            Array.Copy(BitConverter.GetBytes(offset), 0, b, 16, 8);
            ulong x = nonce ^ ((ulong)offset * 0x9E3779B97F4A7C15UL) ^ 0xD1B54A32D192ED03UL;
            if (x == 0) x = 1;
            for (int i = 24; i + 8 <= b.Length; i += 8)
            {
                x ^= x >> 12; x ^= x << 25; x ^= x >> 27;       // xorshift64*
                ulong v = x * 0x2545F4914F6CDD1DUL;
                for (int k = 0; k < 8; k++) b[i + k] = (byte)(v >> (8 * k));
            }
        }

        private static bool Equal(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
