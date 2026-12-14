using System;
using System.IO;

namespace BrightVision.Export
{
    // One invocation covers one component/material/transform batch. Only
    // scratch storage is reused. No mesh, array or mapping escapes a batch.
    internal static class ExactVertexWeld
    {
        internal sealed class Mesh
        {
            internal double[] Positions, Normals, Uv;
            internal int[] Indices;
            internal int UniqueVertices;
        }

        // The hash only picks a starting slot. Compare the eight original
        // IEEE-754 bit patterns, including signed zeros, before merging.
        private static long Bits(double value) { return BitConverter.DoubleToInt64Bits(value); }
        private static bool Same(double[] p, double[] n, double[] uv, int a, int b)
        {
            int x = a * 3, y = b * 3;
            return Bits(p[x]) == Bits(p[y]) && Bits(p[x+1]) == Bits(p[y+1]) && Bits(p[x+2]) == Bits(p[y+2])
                && Bits(n[x]) == Bits(n[y]) && Bits(n[x+1]) == Bits(n[y+1]) && Bits(n[x+2]) == Bits(n[y+2])
                && Bits(uv[2*a]) == Bits(uv[2*b]) && Bits(uv[2*a+1]) == Bits(uv[2*b+1]);
        }

        private static int Hash(double[] p, double[] n, double[] uv, int i)
        {
            unchecked
            {
                // Mix high and low mantissa / exponent bits before masking.
                int k = i * 3, t = i * 2;
                const ulong multiplier = 1099511628211UL;
                ulong h = (ulong)Bits(p[k]);
                h = h * multiplier ^ (ulong)Bits(p[k+1]);
                h = h * multiplier ^ (ulong)Bits(p[k+2]);
                h = h * multiplier ^ (ulong)Bits(n[k]);
                h = h * multiplier ^ (ulong)Bits(n[k+1]);
                h = h * multiplier ^ (ulong)Bits(n[k+2]);
                h = h * multiplier ^ (ulong)Bits(uv[t]);
                h = h * multiplier ^ (ulong)Bits(uv[t+1]);
                h = (h ^ (h >> 33)) * 0xff51afd7ed558ccdUL;
                h = (h ^ (h >> 33)) * 0xc4ceb9fe1a85ec53UL;
                return (int)(h ^ (h >> 33));
            }
        }

        private static void Finite(double[] values, int count)
        {
            for (int i = 0; i < count; i++)
                if (Double.IsNaN(values[i]) || Double.IsInfinity(values[i])) throw new InvalidDataException("Non-finite tuple value.");
        }

        internal sealed class Workspace
        {
            // Zero denotes empty. Every valid one-based source index fits in
            // 16 bits. Maximum load is 50%, so probing always finds an end.
            private readonly ushort[] slots;
            private readonly int maximum;
            internal int RetainedBytes { get { return slots.Length * sizeof(ushort); } }
            internal Workspace(int maximumVertices)
            {
                if (maximumVertices < 1 || maximumVertices > 60000) throw new ArgumentOutOfRangeException("maximumVertices");
                maximum = maximumVertices;
                slots = new ushort[TableSize(maximum)];
            }
            private static int TableSize(int vertices)
            {
                int size = 2;
                while (size < vertices * 2) size <<= 1;
                return size;
            }

            internal Mesh Weld(double[] p, double[] n, double[] uv, int count)
            {
                if (count <= 0 || count > maximum || p.Length < count * 3 || n.Length < count * 3 || uv.Length < count * 2)
                    throw new InvalidDataException("Invalid mesh layout.");
                Finite(p, count * 3); Finite(n, count * 3); Finite(uv, count * 2);
                int size = TableSize(count), mask = size - 1;
                Array.Clear(slots, 0, size);
                int[] remap = new int[count];
                int unique = 0;
                for (int i = 0; i < count; i++)
                {
                    int slot = Hash(p, n, uv, i) & mask;
                    while (slots[slot] != 0 && !Same(p, n, uv, slots[slot] - 1, i)) slot = (slot + 1) & mask;
                    if (slots[slot] == 0) { slots[slot] = (ushort)(i + 1); remap[i] = unique++; }
                    else remap[i] = remap[slots[slot] - 1];
                }
                // Allocate only the exact result. Input remains unchanged, and
                // subsequent frames cannot alias a previously emitted mesh.
                double[] positions = new double[unique * 3], normals = new double[unique * 3], outputUv = new double[unique * 2];
                if (unique == count)
                {
                    Array.Copy(p, positions, positions.Length);
                    Array.Copy(n, normals, normals.Length);
                    Array.Copy(uv, outputUv, outputUv.Length);
                }
                else for (int i = 0, dst = 0; dst < unique; i++)
                {
                    if (remap[i] != dst) continue;
                    int a = i * 3, b = dst * 3;
                    positions[b] = p[a]; positions[b+1] = p[a+1]; positions[b+2] = p[a+2];
                    normals[b] = n[a]; normals[b+1] = n[a+1]; normals[b+2] = n[a+2];
                    outputUv[dst*2] = uv[i*2]; outputUv[dst*2+1] = uv[i*2+1];
                    dst++;
                }
                return new Mesh { Positions=positions, Normals=normals, Uv=outputUv, Indices=remap, UniqueVertices=unique };
            }
        }

        internal static Mesh Apply(double[] positions, int[] indices, double[] normals, double[] uv)
        {
            if (positions == null || indices == null || normals == null || uv == null) throw new ArgumentNullException("arrays");
            int count = positions.Length / 3;
            if (count == 0 || count > 60000 || positions.Length % 3 != 0 || indices.Length == 0 || indices.Length > 60000 ||
                indices.Length % 3 != 0 || normals.Length != positions.Length || uv.Length != count * 2) throw new InvalidDataException("Invalid mesh layout.");
            foreach (int index in indices) if (index < 0 || index >= count) throw new InvalidDataException("Index out of range.");
            Mesh mesh = new Workspace(count).Weld(positions, normals, uv, count);
            int[] remap = mesh.Indices;
            mesh.Indices = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++) mesh.Indices[i] = remap[indices[i]];
            return mesh;
        }
    }
}
