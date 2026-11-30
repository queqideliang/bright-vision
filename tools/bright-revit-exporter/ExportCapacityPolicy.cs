using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace BrightVision.Export
{
    internal sealed class ExportCapacityPolicy
    {
        internal const long GiB = 1024L * 1024 * 1024;
        internal const long MaximumConfiguredZipBytes = 1024L * GiB;
        internal const long MaximumConfiguredUncompressedBytes = 8L * MaximumConfiguredZipBytes;
        internal readonly long MaximumZipBytes, MaximumUncompressedBytes, MinimumFreeDiskBytes, PhysicalMemoryBytes;
        internal readonly string Selection;
        internal readonly bool HardwareFallback;
        private readonly Func<string, long> diskSpace;

        // Injectable byte limits and disk probe keep boundary tests independent
        // of hardware, live free space, and actual multi-gigabyte file writes.
        internal ExportCapacityPolicy(long maximumZipBytes, long maximumUncompressedBytes,
            long minimumFreeDiskBytes, Func<string, long> availableDiskBytes,
            string selection = "custom", long physicalMemoryBytes = 0, bool hardwareFallback = false)
        {
            if (maximumZipBytes < 1 || maximumZipBytes > MaximumConfiguredZipBytes) throw new ArgumentOutOfRangeException("maximumZipBytes", "ZIP 容量必须大于 0 且不超过 1 TiB。");
            if (maximumUncompressedBytes < 1 || maximumUncompressedBytes > MaximumConfiguredUncompressedBytes) throw new ArgumentOutOfRangeException("maximumUncompressedBytes");
            if (minimumFreeDiskBytes < 0) throw new ArgumentOutOfRangeException("minimumFreeDiskBytes");
            MaximumZipBytes = maximumZipBytes; MaximumUncompressedBytes = maximumUncompressedBytes;
            MinimumFreeDiskBytes = minimumFreeDiskBytes; diskSpace = availableDiskBytes ?? ReadAvailableDiskBytes;
            Selection = selection; PhysicalMemoryBytes = physicalMemoryBytes; HardwareFallback = hardwareFallback;
        }

        internal static ExportCapacityPolicy Create(long? maximumZipBytes = null, long? maximumUncompressedBytes = null)
        { return Create(maximumZipBytes, maximumUncompressedBytes, ReadPhysicalMemoryBytes(), ReadAvailableDiskBytes); }

        internal static ExportCapacityPolicy Create(long? maximumZipBytes, long? maximumUncompressedBytes,
            long physicalMemoryBytes, Func<string, long> availableDiskBytes)
        {
            bool fallback = !maximumZipBytes.HasValue && physicalMemoryBytes <= 0;
            long zip = maximumZipBytes ?? AutomaticZipBytes(physicalMemoryBytes);
            if (zip < 1 || zip > MaximumConfiguredZipBytes) throw new ArgumentOutOfRangeException("maximumZipBytes");
            long raw = maximumUncompressedBytes ?? Math.Max(32 * GiB, checked(zip * 8));
            return new ExportCapacityPolicy(zip, raw, GiB, availableDiskBytes,
                maximumZipBytes.HasValue ? "custom" : fallback ? "automatic-fallback" : "automatic", physicalMemoryBytes, fallback);
        }

        internal static long AutomaticZipBytes(long physicalMemoryBytes)
        {
            // Round the reported installed amount up to GiB: hardware reserved
            // memory must not turn a nominal 32 GiB machine into a 16 GiB tier.
            long gib = physicalMemoryBytes <= 0 ? 0 : (physicalMemoryBytes - 1) / GiB + 1;
            if (gib >= 256) return 128 * GiB;
            if (gib >= 128) return 64 * GiB;
            if (gib >= 64) return 32 * GiB;
            if (gib >= 32) return 16 * GiB;
            if (gib >= 16) return 8 * GiB;
            return 4 * GiB;
        }

        internal long AvailableDiskBytes(string directory)
        {
            long value = diskSpace(directory);
            if (value < 0) throw new IOException("无法读取导出磁盘的可用空间。");
            return value;
        }

        internal Dictionary<string, object> Manifest()
        {
            return new Dictionary<string, object> {
                {"selection", Selection}, {"maximumZipBytes", MaximumZipBytes},
                {"maximumUncompressedBytes", MaximumUncompressedBytes}, {"minimumFreeDiskBytes", MinimumFreeDiskBytes},
                {"physicalMemoryBytes", PhysicalMemoryBytes}, {"hardwareFallback", HardwareFallback},
                {"diskCheck", "before compressed writes; refreshed each entry, 4 MiB growth, or 250 ms"},
                {"scope", "export byte budgets; does not guarantee whole-model viewer memory capacity"}
            };
        }

        internal static string DisplayBytes(long bytes)
        { return bytes % GiB == 0 ? (bytes / GiB).ToString(CultureInfo.InvariantCulture) + " GiB" : bytes.ToString(CultureInfo.InvariantCulture) + " 字节"; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            internal uint Length, MemoryLoad;
            internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, out ulong total, out ulong free);

        internal static long ReadPhysicalMemoryBytes()
        {
            try { MemoryStatus status = new MemoryStatus(); status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)); return GlobalMemoryStatusEx(ref status) && status.TotalPhysical <= Int64.MaxValue ? (long)status.TotalPhysical : 0; }
            catch (DllNotFoundException) { return 0; }
            catch (EntryPointNotFoundException) { return 0; }
        }
        private static long ReadAvailableDiskBytes(string directory)
        {
            ulong available, total, free;
            if (!GetDiskFreeSpaceEx(directory, out available, out total, out free)) throw new IOException("无法读取导出磁盘的可用空间。", new Win32Exception(Marshal.GetLastWin32Error()));
            return available > Int64.MaxValue ? Int64.MaxValue : (long)available;
        }
    }
}
