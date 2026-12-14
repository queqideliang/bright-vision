using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;

namespace BrightVision.Export
{
    internal sealed class RecordSink
    {
        private readonly PackageWriter owner;
        private readonly string folder;
        private readonly string stem;
        private readonly bool array;
        private readonly StringBuilder buffer = new StringBuilder();
        private int records;
        private int chunk;

        internal RecordSink(PackageWriter owner, string folder, string stem, bool array)
        { this.owner = owner; this.folder = folder; this.stem = stem; this.array = array; }

        internal void Add(string id, object value)
        {
            long started = Stopwatch.GetTimestamp();
            string encoded = Json.Encode(value);
            owner.RecordSerializationTicks(Stopwatch.GetTimestamp() - started);
            if (encoded.Length > 24 * 1024 * 1024) owner.Limit("单条模型记录过大，无法安全加载");
            if (records > 0 && (records >= 500 || buffer.Length - 1 + encoded.Length > 4 * 1024 * 1024)) Flush();
            if (records == 0) buffer.Append(array ? '[' : '{');
            if (records++ > 0) buffer.Append(',');
            if (!array) buffer.Append(Json.Encode(id)).Append(':');
            buffer.Append(encoded);
        }

        internal void Flush()
        {
            if (records == 0) return;
            buffer.Append(array ? ']' : '}');
            owner.WriteText(folder + "/" + stem + (++chunk).ToString("D5") + ".json", buffer.ToString());
            buffer.Clear(); records = 0;
        }
    }

    internal sealed class PackageWriter : IDisposable
    {
        private readonly string destination;
        private readonly string temporary;
        private readonly FileStream file;
        private readonly CompressionLevel compression;
        private readonly ExportCapacityPolicy capacity;
        private long diskBytesAtCheck, zipBytesAtDiskCheck, nextDiskCheckTick;
        private ZipArchive zip;
        private bool completed;
        private bool disposed;
        private readonly HashSet<string> geometryIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> materialIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly RecordSink components;
        private readonly RecordSink geometries;
        private readonly BinaryGeometrySink binaryGeometries;
        private readonly RecordSink nodes;
        private readonly RecordSink materials;
        private readonly RecordSink properties;
        private readonly Dictionary<string, LevelRecord> levels = new Dictionary<string, LevelRecord>(StringComparer.Ordinal);
        internal int ComponentCount { get; private set; }
        internal int NodeCount { get; private set; }
        internal int GeometryCount { get { return geometryIds.Count; } }
        internal long TriangleCount { get; private set; }
        internal long ModelJsonBytes { get; private set; }
        internal long BinaryGeometryBytes { get; private set; }
        internal int TextureCount { get; private set; }
        internal int AssetCount { get; private set; }
        internal long AssetBytes { get; private set; }
        private long jsonBytesWritten;
        private long bufferedBinaryGeometryBytes;
        private long serializationTicks, compressionTicks, geometryHashTicks;
        // Only used within the synchronous export callback. Large exceptional
        // records do not become the new retained working set.
        private byte[] geometryScratch;
        private SHA256 geometryDigest;
        private long recordCount;
        internal string FailureReason { get; private set; }
        internal long WrittenJsonBytes { get { return jsonBytesWritten; } }
        internal long CurrentZipBytes { get { if (file == null || disposed || completed) return finalZipBytes; try { return file.Length; } catch (ObjectDisposedException) { return finalZipBytes; } } }
        private long finalZipBytes;
        internal double SerializationMilliseconds { get { return serializationTicks * 1000.0 / Stopwatch.Frequency; } }
        internal double CompressionMilliseconds { get { return compressionTicks * 1000.0 / Stopwatch.Frequency; } }
        internal double GeometryHashMilliseconds { get { return geometryHashTicks * 1000.0 / Stopwatch.Frequency; } }
        internal void RecordSerializationTicks(long ticks) { serializationTicks += ticks; }
        internal readonly List<string> Warnings = new List<string>();
        // Optional producer-thread observations. They describe reached checkpoints,
        // not a timer heartbeat or a guarantee that the next operation will finish.
        internal Action<string> ProgressChanged { get; set; }

        private void ReportProgress(string stage)
        {
            Action<string> observer = ProgressChanged;
            if (observer == null) return;
            // Progress reporting must never interrupt or invalidate the ZIP transaction.
            try { observer(stage); }
            catch (Exception) { }
        }

        internal PackageWriter(string path) : this(path, true) { }
        internal PackageWriter(string path, bool fastCompression) : this(path, fastCompression, ExportCapacityPolicy.Create()) { }
        internal PackageWriter(string path, bool fastCompression, ExportCapacityPolicy capacityPolicy) : this(path, fastCompression, capacityPolicy, false) { }
        internal PackageWriter(string path, bool fastCompression, ExportCapacityPolicy capacityPolicy, bool binaryGeometry)
            : this(path, fastCompression, capacityPolicy, binaryGeometry, false) { }
        internal PackageWriter(string path, bool fastCompression, ExportCapacityPolicy capacityPolicy, bool binaryGeometry, bool storeOnly)
        {
            if (capacityPolicy == null) throw new ArgumentNullException("capacityPolicy");
            capacity = capacityPolicy;
            compression = storeOnly ? CompressionLevel.NoCompression :
                (fastCompression ? CompressionLevel.Fastest : CompressionLevel.Optimal);
            destination = Path.GetFullPath(path);
            if (!Directory.Exists(Path.GetDirectoryName(destination))) throw new DirectoryNotFoundException("Choose an existing output folder.");
            CheckDiskSpace(0, true);
            temporary = Path.Combine(Path.GetDirectoryName(destination), "." + Path.GetFileName(destination) + ".bright-" + Guid.NewGuid().ToString("N") + ".tmp");
            file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            zip = new ZipArchive(new CapacityStream(file, this), ZipArchiveMode.Create, true, new UTF8Encoding(false));
            components = new RecordSink(this, "components", "components", true);
            geometries = new RecordSink(this, "geometries", "g", false);
            if (binaryGeometry) binaryGeometries = new BinaryGeometrySink(this);
            nodes = new RecordSink(this, "nodes", "n", false);
            materials = new RecordSink(this, "materials", "m", false);
            properties = new RecordSink(this, "properties", "p", false);
            AddMaterial("default", Fields("color", "#b5c4d5", "opacity", 1.0));
            if (capacity.HardwareFallback) Warnings.Add("无法读取物理内存，自动容量已回退为 4 GiB；可在导出选项中手动调整。");
        }

        internal static Dictionary<string, object> Fields(params object[] pairs)
        {
            Dictionary<string, object> result = new Dictionary<string, object>(pairs.Length / 2, StringComparer.Ordinal);
            for (int i = 0; i < pairs.Length; i += 2) result.Add((string)pairs[i], pairs[i + 1]);
            return result;
        }

        internal static double[] Identity()
        { return new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }; }

        internal static string Hash(string text)
        {
            using (SHA256 sha = SHA256.Create()) return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        private static string Hex(byte[] bytes)
        {
            const string digits = "0123456789abcdef";
            char[] result = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                result[i * 2] = digits[bytes[i] >> 4];
                result[i * 2 + 1] = digits[bytes[i] & 15];
            }
            return new string(result);
        }

        private static SHA256 GeometryHasher()
        {
#if BRIGHT_NET45 || BRIGHT_NET48
            // .NET Framework defaults to SHA256Managed. Prefer the Windows
            // provider for the same SHA-256 result on legacy Revit hosts.
            try { return new SHA256Cng(); }
            catch (PlatformNotSupportedException) { }
            catch (CryptographicException) { }
#endif
            return SHA256.Create();
        }

        private byte[] PackingBuffer(int required)
        {
            if (required > 4 * 1024 * 1024) return new byte[required];
            if (geometryScratch == null || geometryScratch.Length < required)
            {
                int length = 4096;
                while (length < required) length *= 2;
                geometryScratch = new byte[length];
            }
            return geometryScratch;
        }

        internal string AddGeometry(double[] positions, int[] indices, double[] normals, double[] uv)
        {
            long started = Stopwatch.GetTimestamp();
            if (positions.Length == 0 || positions.Length % 3 != 0 || indices.Length == 0 || indices.Length % 3 != 0 ||
                normals.Length != positions.Length || uv.Length != positions.Length / 3 * 2) throw new InvalidDataException("Invalid mesh layout.");
            foreach (int index in indices) if (index < 0 || index >= positions.Length / 3) throw new InvalidDataException("Mesh index out of range.");
            string id;
            foreach (double x in positions) Finite(x);
            foreach (double x in normals) Finite(x);
            foreach (double x in uv) Finite(x);
            if (binaryGeometries != null) binaryGeometries.CheckSize(66, positions.Length, indices.Length, normals.Length, uv.Length);
            byte[] packed;
            if (BitConverter.IsLittleEndian)
            {
                // Same byte layout as BinaryWriter, with contiguous copies instead
                // of hundreds of thousands of individual method calls per mesh.
                int length = checked(8 + positions.Length * 8 + indices.Length * 4 + normals.Length * 8 + uv.Length * 8);
                byte[] bytes = packed = PackingBuffer(length);
                int offset = 0;
                Buffer.BlockCopy(BitConverter.GetBytes(positions.Length), 0, bytes, offset, 4); offset += 4;
                Buffer.BlockCopy(positions, 0, bytes, offset, positions.Length * 8); offset += positions.Length * 8;
                Buffer.BlockCopy(BitConverter.GetBytes(indices.Length), 0, bytes, offset, 4); offset += 4;
                Buffer.BlockCopy(indices, 0, bytes, offset, indices.Length * 4); offset += indices.Length * 4;
                Buffer.BlockCopy(normals, 0, bytes, offset, normals.Length * 8); offset += normals.Length * 8;
                Buffer.BlockCopy(uv, 0, bytes, offset, uv.Length * 8);
                if (geometryDigest == null) geometryDigest = GeometryHasher();
                id = "g-" + Hex(geometryDigest.ComputeHash(bytes, 0, length));
            }
            else using (MemoryStream bytes = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(bytes))
            {
                writer.Write(positions.Length); foreach (double x in positions) writer.Write(x);
                writer.Write(indices.Length); foreach (int x in indices) writer.Write(x);
                foreach (double x in normals) writer.Write(x);
                foreach (double x in uv) writer.Write(x);
                writer.Flush();
                using (SHA256 hash = SHA256.Create()) id = "g-" + Hex(hash.ComputeHash(bytes.GetBuffer(), 0, checked((int)bytes.Length)));
                packed = bytes.ToArray();
            }
            geometryHashTicks += Stopwatch.GetTimestamp() - started;
            if (!geometryIds.Contains(id))
            {
                if (geometryIds.Count >= 1000000) Limit("独立几何已达到 100 万条");
                CheckRecordBudget();
                if (binaryGeometries == null) geometries.Add(id, Fields("type", "MESH", "positions", positions, "indices", indices, "normals", normals, "uv", uv));
                else binaryGeometries.Add(id, positions.Length, indices.Length, normals.Length, uv.Length, packed);
                geometryIds.Add(id);
            }
            return id;
        }

        private static void Finite(double value)
        { if (Double.IsNaN(value) || Double.IsInfinity(value)) throw new InvalidDataException("Non-finite geometry coordinate."); }

        internal string AddNode(string geometryId, string materialId, double[] matrix, int triangles)
        {
            if (matrix.Length != 16) throw new InvalidDataException("Invalid transform.");
            foreach (double value in matrix) Finite(value);
            if (NodeCount >= 2000000) Limit("合并后的几何节点已达到 200 万条");
            CheckRecordBudget();
            string id = "n-" + (NodeCount + 1).ToString("D9");
            nodes.Add(id, Fields("geometry", geometryId, "material", materialId, "matrix", matrix));
            NodeCount++;
            TriangleCount += triangles;
            return id;
        }

        internal void AddMaterial(string id, Dictionary<string, object> value)
        { if (materialIds.Add(id)) { CheckRecordBudget(); materials.Add(id, value); } }

        internal void AddProperties(string id, Dictionary<string, object> value) { CheckRecordBudget(); properties.Add(id, value); }

        // 索引版属性通过受控写入器直接输出 int 数组；兼容入口保留给旧夹具和其他调用方。
        internal void AddProperties(string id, IJsonWritable value) { CheckRecordBudget(); properties.Add(id, value); }

        internal void AddComponent(Dictionary<string, object> value, string levelName, double? elevation, string category)
        {
            if (ComponentCount >= 500000) Limit("构件记录已达到 50 万条");
            CheckRecordBudget();
            components.Add(null, value);
            ComponentCount++;
            LevelRecord level;
            if (!levels.TryGetValue(levelName, out level)) { level = new LevelRecord(elevation); levels.Add(levelName, level); }
            else if (!elevation.HasValue || !level.Elevation.HasValue || Math.Abs(level.Elevation.Value - elevation.Value) > 0.000001)
                level.Elevation = null;
            List<object> group;
            if (!level.Elements.TryGetValue(category, out group)) { group = new List<object>(); level.Elements.Add(category, group); }
            group.Add(Fields("id", value["Id"]));
        }

        // A tilted document's level plane does not have one world Z elevation.
        // Basis columns are unitless; translation and elevation use metres.
        internal static double? HorizontalLevelElevation(double[] matrix, double elevation)
        {
            if (matrix.Length != 16) throw new InvalidDataException("Invalid document transform.");
            if (Math.Abs(matrix[2]) > 0.000000001 || Math.Abs(matrix[6]) > 0.000000001 || Math.Abs(matrix[10]) < 0.000000001) return null;
            return matrix[10] * elevation + matrix[14];
        }

        internal void WriteText(string name, string text)
        {
            long bytes = Encoding.UTF8.GetByteCount(text);
            CheckUncompressedBudget(bytes);
            CheckDiskSpace(0, true);
            RegisterEntry(name);
            long started = Stopwatch.GetTimestamp();
            ZipArchiveEntry entry = zip.CreateEntry(name, compression);
            int bufferSize = Math.Max(1024, Math.Min(16384, text.Length));
            using (StreamWriter writer = new StreamWriter(entry.Open(), new UTF8Encoding(false), bufferSize)) writer.Write(text);
            compressionTicks += Stopwatch.GetTimestamp() - started;
            jsonBytesWritten = checked(jsonBytesWritten + bytes);
            CheckZipBudget();
        }

        internal void CheckRecordBudget()
        { if (recordCount >= 8000000) Limit("模型数据记录已达到查看器的 800 万条上限"); recordCount++; }

        private void CheckZipBudget()
        { finalZipBytes = file.Length; if (finalZipBytes > capacity.MaximumZipBytes) Limit("ZIP 已超过所选 " + ExportCapacityPolicy.DisplayBytes(capacity.MaximumZipBytes) + " 容量上限"); }

        private void CheckUncompressedBudget(long additionalBytes)
        {
            long remaining = capacity.MaximumUncompressedBytes - AssetBytes - jsonBytesWritten - BinaryGeometryBytes - bufferedBinaryGeometryBytes;
            if (additionalBytes < 0 || remaining < 0 || additionalBytes > remaining)
                Limit("未压缩数据超过所选 " + ExportCapacityPolicy.DisplayBytes(capacity.MaximumUncompressedBytes) + " 上限");
        }

        private void CheckDiskSpace(long additionalBytes, bool force)
        {
            long size = file == null ? 0 : file.Length, now = Stopwatch.GetTimestamp();
            if (force || now >= nextDiskCheckTick || size - zipBytesAtDiskCheck >= 4L * 1024 * 1024)
            {
                try { diskBytesAtCheck = capacity.AvailableDiskBytes(Path.GetDirectoryName(destination)); }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is UnauthorizedAccessException) && !(error is NotSupportedException)) throw;
                    Limit("无法检查导出磁盘的剩余空间：" + error.Message);
                }
                zipBytesAtDiskCheck = size; nextDiskCheckTick = now + Stopwatch.Frequency / 4;
            }
            long consumed = Math.Max(0, size - zipBytesAtDiskCheck);
            if (diskBytesAtCheck < capacity.MinimumFreeDiskBytes || consumed > diskBytesAtCheck - capacity.MinimumFreeDiskBytes ||
                additionalBytes > diskBytesAtCheck - capacity.MinimumFreeDiskBytes - consumed)
                Limit("导出磁盘剩余空间不足，需保留 " + ExportCapacityPolicy.DisplayBytes(capacity.MinimumFreeDiskBytes) + " 可用空间；请更换导出磁盘或释放空间");
        }

        private void BeforeCompressedWrite(int bytes)
        {
            if (!String.IsNullOrEmpty(FailureReason)) throw new InvalidDataException(FailureReason);
            long end = checked(file.Position + bytes), size = file.Length;
            if (Math.Max(size, end) > capacity.MaximumZipBytes) Limit("ZIP 已超过所选 " + ExportCapacityPolicy.DisplayBytes(capacity.MaximumZipBytes) + " 容量上限");
            CheckDiskSpace(Math.Max(0, end - size), false);
        }

        internal void Limit(string reason)
        {
            if (String.IsNullOrEmpty(FailureReason)) FailureReason = reason + "。当前已写构件 " + ComponentCount + "、节点 " + NodeCount + "、独立几何 " + GeometryCount
                + "。可调整容量、输出磁盘或三维视图范围后重试；已存在的目标 ZIP 保持不变。";
            throw new InvalidDataException(FailureReason);
        }

        private void RegisterEntry(string name)
        {
            if (disposed || completed || zip == null) throw new InvalidOperationException("The model package is closed.");
            if (String.IsNullOrEmpty(name) || name.Length > 220 || name.StartsWith("/", StringComparison.Ordinal) || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0)
                throw new InvalidDataException("Invalid package path.");
            foreach (string part in name.Split('/'))
                if (part.Length == 0 || part == "." || part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("Invalid package path.");
            if (!entryNames.Add(name)) throw new InvalidDataException("Duplicate package entry: " + name);
            if (entryNames.Count > 1000000) Limit("ZIP 条目超过查看器的 100 万项上限");
        }

        internal void AddJsonFile(string relativePath, object value)
        {
            if (!relativePath.StartsWith("metadata/", StringComparison.Ordinal) || !relativePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Additional JSON must use metadata/*.json.");
            WriteText(relativePath, Json.Encode(value));
        }

        internal void AddFile(string relativePath, string sourcePath)
        {
            bool texture = relativePath.StartsWith("texture/", StringComparison.Ordinal);
            if (!texture && !relativePath.StartsWith("drawings/", StringComparison.Ordinal))
                throw new InvalidDataException("Additional assets must use texture/ or drawings/.");
            string extension = Path.GetExtension(relativePath).ToLowerInvariant();
            if (texture && (relativePath.Substring(8).IndexOf('/') >= 0 || (extension != ".png" && extension != ".jpg" && extension != ".jpeg" && extension != ".webp")))
                throw new InvalidDataException("Unsupported texture asset.");
            using (FileStream source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (source.Length > 512L * 1024 * 1024) Limit("单个附件超过 512 MiB");
                CheckUncompressedBudget(source.Length);
                CheckDiskSpace(0, true);
                RegisterEntry(relativePath);
                ZipArchiveEntry entry = zip.CreateEntry(relativePath, texture && compression != CompressionLevel.NoCompression ? CompressionLevel.Fastest : compression);
                using (Stream target = entry.Open()) source.CopyTo(target);
                AssetBytes = checked(AssetBytes + source.Length);
                AssetCount++;
                if (texture) TextureCount++;
                CheckZipBudget();
            }
        }

        internal void Complete(Dictionary<string, object> manifest)
        {
            if (!String.IsNullOrEmpty(FailureReason)) throw new InvalidDataException(FailureReason);
            if (ComponentCount == 0 || NodeCount == 0 || GeometryCount == 0) throw new InvalidDataException("The 3D view has no exported mesh geometry.");
            ReportProgress("packaging-records");
            components.Flush(); ReportProgress("packaging-records");
            if (binaryGeometries == null) geometries.Flush(); else binaryGeometries.Flush();
            ReportProgress("packaging-records");
            nodes.Flush(); ReportProgress("packaging-records");
            materials.Flush(); ReportProgress("packaging-records");
            properties.Flush(); ReportProgress("packaging-records");
            ReportProgress("packaging-metadata");
            Dictionary<string, object> levelData = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, LevelRecord> level in levels)
            {
                Dictionary<string, object> groups = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, List<object>> group in level.Value.Elements) groups.Add(group.Key, group.Value);
                levelData.Add(level.Key, Fields("attribute", level.Value.Elevation.HasValue ? Fields("elevation", level.Value.Elevation.Value) : Fields(), "elements", groups));
            }
            WriteText("LevelInfo.json", Json.Encode(levelData));
            ReportProgress("packaging-metadata");
            manifest["lengthUnit"] = "m";
            if (binaryGeometries != null) manifest["geometryEncoding"] = "bv-geometry-v1";
            manifest["textureImages"] = TextureCount > 0;
            manifest["textureCount"] = TextureCount;
            manifest["assetCount"] = AssetCount;
            manifest["assetBytes"] = AssetBytes;
            manifest["components"] = ComponentCount;
            manifest["nodes"] = NodeCount;
            manifest["uniqueGeometries"] = GeometryCount;
            manifest["placedTriangles"] = TriangleCount;
            manifest["warnings"] = Warnings;
            ModelJsonBytes = jsonBytesWritten;
            object existingStatistics;
            Dictionary<string, object> statistics = manifest.TryGetValue("exportStatistics", out existingStatistics) ? existingStatistics as Dictionary<string, object> : null;
            if (statistics == null) { statistics = Fields(); manifest["exportStatistics"] = statistics; }
            statistics["modelJsonBytes"] = ModelJsonBytes;
            statistics["modelJsonBytesScope"] = "model-json-excluding-manifest";
            statistics["binaryGeometryBytes"] = BinaryGeometryBytes;
            statistics["assetBytes"] = AssetBytes;
            statistics["exportDataBytes"] = checked(ModelJsonBytes + BinaryGeometryBytes + AssetBytes);
            statistics["compression"] = compression == CompressionLevel.NoCompression ? "none" :
                (compression == CompressionLevel.Fastest ? "fastest" : "optimal");
            statistics["recordSerializationMilliseconds"] = SerializationMilliseconds;
            statistics["zipWriteMilliseconds"] = CompressionMilliseconds;
            statistics["geometryValidationAndHashMilliseconds"] = GeometryHashMilliseconds;
            statistics["capacityPolicy"] = capacity.Manifest();
            manifest["capacityPolicy"] = capacity.Manifest();
            WriteText("manifest.json", Json.Encode(manifest));
            ReportProgress("packaging-metadata");
            ReportProgress("packaging-archive");
            zip.Dispose(); zip = null;
            CheckZipBudget();
            finalZipBytes = file.Length;
            ReportProgress("packaging-archive");
            ReportProgress("packaging-flushing");
            CheckDiskSpace(0, true);
            try { file.Flush(true); }
            catch (IOException error) { if (String.IsNullOrEmpty(FailureReason)) FailureReason = "导出磁盘写入失败：" + error.Message; throw; }
            ReportProgress("packaging-flushing");
            ReportProgress("committing");
            file.Dispose();
            // Both paths are in the same folder. Replace is atomic and retains
            // the old destination on failure; never delete a user's old ZIP first.
            if (File.Exists(destination)) File.Replace(temporary, destination, null, true);
            else File.Move(temporary, destination);
            completed = true;
            // Only the caller may publish the terminal successful export status.
            ReportProgress("committing");
        }

        public void Dispose()
        {
            if (disposed) return; disposed = true;
            Exception cleanupError = null;
            try { if (zip != null) { zip.Dispose(); zip = null; } }
            catch (Exception error) { cleanupError = error; }
            try { file.Dispose(); }
            catch (Exception error) { if (cleanupError == null) cleanupError = error; }
            finally
            {
                if (binaryGeometries != null) binaryGeometries.Dispose();
                if (geometryDigest != null) { geometryDigest.Dispose(); geometryDigest = null; }
                geometryScratch = null;
                try { if (!completed && File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception error)
                {
                    if (cleanupError == null) cleanupError = error;
                    Warnings.Add("未能清理未完成导出的临时文件：" + temporary + "；" + error.Message);
                }
            }
            // Cleanup is always attempted. A secondary dispose/delete failure
            // must not replace the first recorded budget or disk-write failure.
            if (cleanupError != null && String.IsNullOrEmpty(FailureReason)) ExceptionDispatchInfo.Capture(cleanupError).Throw();
        }

        private void WriteBinaryGeometry(string name, byte[] bytes, int length)
        {
            // Pending chunk bytes were charged before buffering. They remain
            // part of the total while JSON and assets are written in between.
            CheckUncompressedBudget(0);
            CheckDiskSpace(0, true);
            RegisterEntry(name);
            long started = Stopwatch.GetTimestamp();
            ZipArchiveEntry entry = zip.CreateEntry(name, compression);
            using (Stream target = entry.Open())
                for (int at = 0; at < length; at += 64 * 1024)
                    target.Write(bytes, at, Math.Min(64 * 1024, length - at));
            compressionTicks += Stopwatch.GetTimestamp() - started;
            BinaryGeometryBytes = checked(BinaryGeometryBytes + length);
            bufferedBinaryGeometryBytes -= length;
            CheckZipBudget();
        }

        // Independent BV encoding. Float64 source coordinates and existing
        // content identifiers are retained; rendering precision is a reader choice.
        private sealed class BinaryGeometrySink : IDisposable
        {
            private const int TargetBytes = 16 * 1024 * 1024;
            private const int MaximumBytes = 64 * 1024 * 1024;
            private readonly PackageWriter owner;
            private MemoryStream buffer;
            private int records, chunk;
            private static readonly byte[] Magic = Encoding.ASCII.GetBytes("BVGEOM01");

            internal BinaryGeometrySink(PackageWriter owner) { this.owner = owner; }
            private static long Align8(long value) { return checked((value + 7) / 8 * 8); }
            internal int CheckSize(int idBytes, int positions, int indices, int normals, int uv)
            {
                long size = Align8(32L + idBytes) + positions * 8L;
                size = Align8(size + indices * 4L) + normals * 8L + uv * 8L;
                size = Align8(size);
                if (size > MaximumBytes - 16) owner.Limit("单条二进制几何超过 64 MiB 分块上限");
                return checked((int)size);
            }

            internal void Add(string id, int positions, int indices, int normals, int uv, byte[] packed)
            {
                byte[] idBytes = Encoding.UTF8.GetBytes(id);
                if (id.Length == 0 || id.Length > 1024 || idBytes.Length > 4096) throw new InvalidDataException("Invalid geometry identifier.");
                int recordBytes = CheckSize(idBytes.Length, positions, indices, normals, uv);
                if (records > 0 && buffer.Length + recordBytes > TargetBytes) Flush();
                long additional = recordBytes + (records == 0 ? 16L : 0L);
                owner.CheckUncompressedBudget(additional);
                if (records == 0)
                {
                    if (buffer == null) buffer = new MemoryStream(Math.Max(TargetBytes, recordBytes + 16));
                    buffer.Write(Magic, 0, Magic.Length);
                    buffer.Write(new byte[8], 0, 8);
                }
                using (BinaryWriter writer = new BinaryWriter(buffer, Encoding.UTF8, true))
                {
                    long start = buffer.Position;
                    writer.Write(recordBytes); writer.Write(idBytes.Length);
                    writer.Write(positions); writer.Write(indices); writer.Write(normals); writer.Write(uv);
                    writer.Write(0); writer.Write(0); writer.Write(idBytes);
                    Pad(writer);
                    int sourceAt = 4;
                    writer.Write(packed, sourceAt, positions * 8); sourceAt += positions * 8 + 4;
                    writer.Write(packed, sourceAt, indices * 4); sourceAt += indices * 4;
                    Pad(writer);
                    writer.Write(packed, sourceAt, normals * 8); sourceAt += normals * 8;
                    writer.Write(packed, sourceAt, uv * 8);
                    Pad(writer);
                    if (buffer.Position - start != recordBytes) throw new InvalidDataException("Binary geometry record length mismatch.");
                }
                records++;
                owner.bufferedBinaryGeometryBytes += additional;
                // Do not retain a large single-record chunk until the next mesh.
                if (buffer.Length >= TargetBytes) Flush();
            }

            private static void Pad(BinaryWriter writer)
            { while ((writer.BaseStream.Position & 7) != 0) writer.Write((byte)0); }

            internal void Flush()
            {
                if (records == 0) return;
                int length = checked((int)buffer.Length);
                buffer.Position = 8;
                using (BinaryWriter writer = new BinaryWriter(buffer, Encoding.UTF8, true)) writer.Write(records);
                owner.WriteBinaryGeometry("geometries/g" + (++chunk).ToString("D5") + ".bin", buffer.GetBuffer(), length);
                if (buffer.Capacity > TargetBytes) { buffer.Dispose(); buffer = null; }
                else buffer.SetLength(0);
                records = 0;
            }

            public void Dispose() { if (buffer != null) { buffer.Dispose(); buffer = null; } }
        }

        // All compressed bytes, including assets and central-directory writes,
        // pass this guard before reaching disk. ZIP64 remains ZipArchive's job.
        private sealed class CapacityStream : Stream
        {
            private readonly FileStream inner; private readonly PackageWriter owner;
            internal CapacityStream(FileStream inner, PackageWriter owner) { this.inner = inner; this.owner = owner; }
            public override bool CanRead { get { return false; } } public override bool CanSeek { get { return true; } } public override bool CanWrite { get { return true; } }
            public override long Length { get { return inner.Length; } }
            public override long Position { get { return inner.Position; } set { inner.Position = value; } }
            public override void Flush()
            {
                try { inner.Flush(); }
                catch (IOException error) { if (String.IsNullOrEmpty(owner.FailureReason)) owner.FailureReason = "导出磁盘写入失败：" + error.Message; throw; }
            }
            public override long Seek(long offset, SeekOrigin origin) { return inner.Seek(offset, origin); }
            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count)
            {
                owner.BeforeCompressedWrite(count);
                try { inner.Write(buffer, offset, count); }
                catch (IOException error) { if (String.IsNullOrEmpty(owner.FailureReason)) owner.FailureReason = "导出磁盘写入失败：" + error.Message; throw; }
            }
        }

        private sealed class LevelRecord
        {
            internal double? Elevation;
            internal readonly Dictionary<string, List<object>> Elements = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            internal LevelRecord(double? elevation) { Elevation = elevation; }
        }
    }
}
