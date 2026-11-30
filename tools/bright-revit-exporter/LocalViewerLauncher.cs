using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace BrightVision.Export
{
    // Only the declared ZIP handoff protocol is eligible, never the .zip association.
    internal static class LocalViewerLauncher
    {
        internal const string Protocol = "Bright.Vision.LocalOpen/1";
        internal const string ExecutableName = "BIM Model Viewer.exe";
        private static string PreferencePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrightVision", "viewer-path.txt"); } }
        internal static bool IsCompatible(string executable)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(executable) || !Path.IsPathRooted(executable) || !String.Equals(Path.GetFileName(executable), ExecutableName, StringComparison.OrdinalIgnoreCase) || !File.Exists(executable)) return false;
                string marker = Path.Combine(Path.GetDirectoryName(executable), "resources", "viewer-open.protocol");
                FileInfo info = new FileInfo(marker);
                return info.Exists && info.Length < 100 && File.ReadAllText(marker).Trim() == Protocol;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }
        internal static string FindViewer()
        {
            List<string> candidates = new List<string>();
            try { if (File.Exists(PreferencePath) && new FileInfo(PreferencePath).Length < 32768) candidates.Add(File.ReadAllText(PreferencePath).Trim()); }
            catch (IOException) { } catch (UnauthorizedAccessException) { } catch (System.Security.SecurityException) { }
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    try
                    {
                        using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                        using (RegistryKey key = root.OpenSubKey(@"Software\BrightVision\Viewer"))
                            if (key != null) candidates.Add(key.GetValue("ExecutablePath") as string);
                    }
                    catch (UnauthorizedAccessException) { } catch (IOException) { } catch (System.Security.SecurityException) { }
            foreach (string candidate in candidates) if (IsCompatible(candidate)) return Path.GetFullPath(candidate);
            return null;
        }
        internal static void RememberViewer(string executable)
        {
            if (!IsCompatible(executable)) throw new InvalidOperationException("请选择支持直接打开模型的 BRIGHT VISION 查看器，旧版 0.7.0 尚不支持此入口。");
            Directory.CreateDirectory(Path.GetDirectoryName(PreferencePath)); File.WriteAllText(PreferencePath, Path.GetFullPath(executable));
        }
        internal static ProcessStartInfo StartInfo(string executable, string modelPath)
        {
            if (!IsCompatible(executable)) throw new InvalidOperationException("查看器不可用或不支持直接打开模型，请选择新版查看器。");
            string model = Path.GetFullPath(modelPath);
            if (model.IndexOf('"') >= 0 || !String.Equals(Path.GetExtension(model), ".zip", StringComparison.OrdinalIgnoreCase) || !File.Exists(model)) throw new FileNotFoundException("导出的模型 ZIP 不存在，请确认文件尚未被移动或删除。", model);
            ProcessStartInfo start = new ProcessStartInfo(executable, "--open-model \"" + model + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable) };
            start.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE"); return start;
        }
        internal static void OpenFolder(string modelPath)
        {
            string model = Path.GetFullPath(modelPath);
            if (model.IndexOf('"') >= 0 || !File.Exists(model)) throw new FileNotFoundException("导出的模型 ZIP 不存在。", model);
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + model + "\"") { UseShellExecute = true });
        }
    }
}
