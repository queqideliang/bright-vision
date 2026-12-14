// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace BrightVision.Export
{
    internal sealed class ScvConversionResult
    {
        internal string OutputPath;
        internal long Bytes;
        internal string[] Warnings;
    }

    // No Revit API calls or shell command composition occur in this bridge.
    // The converter writes only a private job directory. This process commits
    // the verified result with File.Move, which cannot replace an existing SCV.
    internal static class ScvConversionRunner
    {
        private const string Protocol = "BV.SCV.Converter/1";
        // ZIP32 reserves 0xffffffff for ZIP64. Each GLB/JSON entry also has
        // an independent raw size guard in the Node streaming writer.
        internal const long MaximumPackageBytes = 0xfffffffeL;
        internal const long AutomaticMemoryCeiling = 16L * 1024 * 1024 * 1024;
        private const string Prefix = "Bright.Vision.Converter";
        private static readonly string[] AssetNames = { Prefix + ".node.exe", Prefix + ".cjs", Prefix + ".LICENSE" };
        [DataContract] private sealed class Asset
        {
            [DataMember] public string name;
            [DataMember] public long size;
            [DataMember] public string sha256;
        }
        [DataContract] private sealed class Manifest
        {
            [DataMember] public string protocol;
            [DataMember] public int schemaVersion;
            [DataMember] public Asset[] files;
        }
        [DataContract] private sealed class Receipt
        {
            [DataMember] public string protocol;
            [DataMember] public string status;
            [DataMember] public long bytes;
            [DataMember] public string sha256;
            [DataMember] public string[] warnings;
        }
        [DataContract] private sealed class Stage
        { [DataMember] public string phase; }

        private static string DirectoryPath { get { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); } }
        internal static void ValidateAvailability() { ValidateDirectory(DirectoryPath); }
        internal static void ValidateDirectory(string directory)
        {
            string manifestPath = Path.Combine(directory, Prefix + ".json");
            if (!File.Exists(manifestPath)) throw new FileNotFoundException("未安装 SCV 转换组件。请安装包含转换组件的 BV 插件；仍可取消 SCV 选项导出 BV ZIP。", manifestPath);
            Manifest manifest = ReadJson<Manifest>(manifestPath, 131072);
            if (manifest == null || manifest.protocol != Protocol || manifest.schemaVersion != 1 || manifest.files == null || manifest.files.Length != AssetNames.Length)
                throw new InvalidDataException("SCV 转换组件清单无效。");
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Asset asset in manifest.files)
            {
                if (asset == null || Array.IndexOf(AssetNames, asset.name) < 0 || !seen.Add(asset.name)) throw new InvalidDataException("SCV 转换组件文件名无效。");
                string path = Path.Combine(directory, asset.name);
                if (!File.Exists(path) || asset.size <= 0 || new FileInfo(path).Length != asset.size || !String.Equals(Digest(path), asset.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SCV 转换组件缺失或校验失败：" + asset.name);
            }
        }

        internal static ScvConversionResult Convert(string inputZip, string outputScv, long maxOutputBytes, long memoryBytes,
            Func<bool> isCancelled, Action<string> progress)
        { return Convert(inputZip, outputScv, maxOutputBytes, memoryBytes, isCancelled, progress, false); }

        internal static ScvConversionResult Convert(string inputZip, string outputScv, long maxOutputBytes, long memoryBytes,
            Func<bool> isCancelled, Action<string> progress, bool fastCompression)
        { return ConvertWithDirectory(DirectoryPath, inputZip, outputScv, maxOutputBytes, memoryBytes, isCancelled, progress, fastCompression); }

        internal static ScvConversionResult ConvertWithDirectory(string converterDirectory, string inputZip, string outputScv,
            long maxOutputBytes, long memoryBytes, Func<bool> isCancelled, Action<string> progress, bool fastCompression = false)
        {
            if (maxOutputBytes < 1 || maxOutputBytes > MaximumPackageBytes || memoryBytes < 1 || memoryBytes > 1024L * 1024 * 1024 * 1024)
                throw new ArgumentOutOfRangeException("maxOutputBytes", "SCV 输出或内存预算无效。");
            string input = Path.GetFullPath(inputZip), output = Path.GetFullPath(outputScv), parent = Path.GetDirectoryName(output);
            if (!String.Equals(Path.GetExtension(input), ".zip", StringComparison.OrdinalIgnoreCase) || !File.Exists(input)) throw new FileNotFoundException("找不到已导出的 BV ZIP。", input);
            if (!String.Equals(Path.GetExtension(output), ".scv", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("SCV 输出扩展名必须为 .scv。");
            if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("SCV 输出目录不存在。");
            if (File.Exists(output) || Directory.Exists(output)) throw new IOException("同名 SCV 已存在，请更换模型名称或输出目录：" + output);
            CheckCancelled(isCancelled);
            ValidateDirectory(converterDirectory);
            CheckCancelled(isCancelled);
            string job = Path.Combine(parent, ".bv-scv-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(job);
            Process process = null;
            try
            {
                string request = Path.Combine(job, "request.json");
                File.WriteAllText(request, Json.Encode(new Dictionary<string, object> {
                    { "protocol", Protocol }, { "inputZip", input }, { "maxOutputBytes", maxOutputBytes }, { "memoryBytes", memoryBytes },
                    { "fastCompression", fastCompression }
                }), new UTF8Encoding(false));
                var stages = new Queue<string>(); var errors = new StringBuilder(); object gate = new object();
                // Prevent the source ZIP changing while the helper reads it.
                using (var sourceLock = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var start = new ProcessStartInfo {
                        FileName = Path.Combine(converterDirectory, AssetNames[0]),
                        Arguments = "--max-old-space-size=" + Math.Max(64L, Math.Min(8192L, memoryBytes / 1024 / 1024)).ToString(CultureInfo.InvariantCulture)
                            + " " + Quote(Path.Combine(converterDirectory, AssetNames[1])) + " --request " + Quote(request),
                        WorkingDirectory = job, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                    };
                    // Parent developer settings must not inject scripts into the installed helper.
                    foreach (string key in new string[] { "NODE_OPTIONS", "NODE_PATH", "ELECTRON_RUN_AS_NODE", "NODE_V8_COVERAGE" }) start.EnvironmentVariables.Remove(key);
                    process = new Process { StartInfo = start };
                    process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                        if (e.Data == null || e.Data.Length > 8192) return;
                        try {
                            Stage data = ReadJsonText<Stage>(e.Data);
                            if (data != null && !String.IsNullOrWhiteSpace(data.phase)) lock (gate) { if (stages.Count < 64) stages.Enqueue(data.phase.Length > 256 ? data.phase.Substring(0, 256) : data.phase); }
                        } catch (Exception) { }
                    };
                    process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                        if (e.Data != null) lock (gate) { if (errors.Length < 16384) errors.AppendLine(e.Data.Substring(0, Math.Min(e.Data.Length, 16384 - errors.Length))); }
                    };
                    if (!process.Start()) throw new IOException("无法启动本地 SCV 转换组件。");
                    process.BeginOutputReadLine(); process.BeginErrorReadLine();
                    while (!process.WaitForExit(100)) {
                        CheckCancelled(isCancelled);
                        Drain(stages, gate, progress);
                    }
                    process.WaitForExit(); // Complete the bounded stdout/stderr event queues.
                    Drain(stages, gate, progress);
                    CheckCancelled(isCancelled);
                    if (process.ExitCode != 0) {
                        string detail = errors.ToString().Trim();
                        if (detail.Contains("Invalid maxOutputBytes")) detail = "转换组件版本过旧，请使用同一安装包内的插件和转换组件。";
                        else if (detail.Contains("heap out of memory") || detail.Contains("Allocation failed"))
                            detail = "转换组件可用内存不足。请释放内存后用离线工具转换已导出的 ZIP，或分视图导出。";
                        if (detail.Length == 0) detail = "转换进程提前退出，退出码 " + process.ExitCode.ToString(CultureInfo.InvariantCulture) + "。请检查内存、磁盘空间及转换组件。";
                        throw new InvalidDataException("SCV 转换未完成：" + detail);
                    }
                }
                Receipt receipt = ReadJson<Receipt>(Path.Combine(job, "result.json"), 1024 * 1024);
                string converted = Path.Combine(job, "converted.scv");
                if (receipt == null || receipt.protocol != Protocol || receipt.status != "complete" || receipt.bytes < 4 || receipt.bytes > maxOutputBytes
                    || !File.Exists(converted) || new FileInfo(converted).Length != receipt.bytes || !String.Equals(Digest(converted, isCancelled, progress), receipt.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SCV 输出未通过完整性校验。");
                using (var stream = File.OpenRead(converted)) {
                    if (stream.ReadByte() != 80 || stream.ReadByte() != 75 || stream.ReadByte() != 3 || stream.ReadByte() != 4) throw new InvalidDataException("SCV 容器标识无效。");
                }
                CheckCancelled(isCancelled);
                File.Move(converted, output); // Commit once, on the same volume; never overwrite.
                return new ScvConversionResult { OutputPath = output, Bytes = receipt.bytes, Warnings = receipt.warnings ?? new string[0] };
            }
            finally
            {
                if (process != null) {
                    try { if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); } }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                    finally { process.Dispose(); }
                }
                // Only remove the random job directory that this call created.
                string resolved = Path.GetFullPath(job);
                if (String.Equals(Path.GetDirectoryName(resolved), parent, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(resolved).StartsWith(".bv-scv-", StringComparison.Ordinal) && Directory.Exists(resolved)) {
                    // Windows may briefly hold the cancelled child's current
                    // directory even after WaitForExit has returned.
                    for (int attempt = 0; attempt < 6 && Directory.Exists(resolved); attempt++) {
                        if (attempt > 0) System.Threading.Thread.Sleep(25 << (attempt - 1));
                        try { Directory.Delete(resolved, true); break; } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }

        private static void CheckCancelled(Func<bool> cancelled) { if (cancelled != null && cancelled()) throw new OperationCanceledException("SCV 转换已取消，未发布新的 SCV。"); }
        private static void Drain(Queue<string> stages, object gate, Action<string> report) {
            while (true) { string stage; lock (gate) { if (stages.Count == 0) return; stage = stages.Dequeue(); } if (report != null) report("正在转换 SCV：" + stage); }
        }
        private static T ReadJson<T>(string path, int maxBytes) {
            if (!File.Exists(path) || new FileInfo(path).Length > maxBytes) throw new InvalidDataException("SCV 转换记录缺失或过大。");
            using (var stream = File.OpenRead(path)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }
        private static T ReadJsonText<T>(string text) {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text))) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }
        internal static string Digest(string path) {
            return Digest(path, null, null);
        }
        private static string Digest(string path, Func<bool> cancelled, Action<string> progress) {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            using (var hash = SHA256.Create()) {
                byte[] block = new byte[1024 * 1024]; long nextReport = 0; int n;
                while ((n = stream.Read(block, 0, block.Length)) != 0) {
                    CheckCancelled(cancelled);
                    hash.TransformBlock(block, 0, n, block, 0);
                    if (progress != null && stream.Position >= nextReport) {
                        progress("正在转换 SCV：核对 SHA-256 " + (stream.Position * 100 / Math.Max(1L, stream.Length)).ToString(CultureInfo.InvariantCulture) + "%");
                        nextReport = stream.Position + 64L * 1024 * 1024;
                    }
                }
                hash.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
            }
        }
        // Windows CRT quoting: paths are arguments, never shell expressions.
        internal static string Quote(string value) {
            var result = new StringBuilder("\""); int slashes = 0;
            foreach (char c in value) {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') result.Append('\\', slashes * 2 + 1).Append(c);
                else result.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
