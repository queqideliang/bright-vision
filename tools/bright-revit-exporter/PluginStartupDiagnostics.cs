// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Autodesk.Revit.UI;

namespace BrightVision.Revit
{
    // Startup-only metadata: this logger never opens or inspects a model.
    // Each record is independent JSON so a support collector can select fields
    // without returning local paths or the full exception to another machine.
    internal sealed class PluginStartupDiagnostics
    {
        private string logPath;
        private bool hasWritten;
        private string pluginPath;
        private string pluginVersion;
        private string hostNumber;
        private string hostBuild;
        private string clrVersion;
        internal string Stage { get; private set; }
        internal string EntryLocation { get; set; }

        private PluginStartupDiagnostics() { Stage = "startup"; EntryLocation = "none"; }

        internal static PluginStartupDiagnostics Begin(UIControlledApplication application)
        {
            var diagnostics = new PluginStartupDiagnostics();
            diagnostics.pluginPath = Read(delegate { return Assembly.GetExecutingAssembly().Location; });
            diagnostics.pluginVersion = Read(delegate { return Assembly.GetExecutingAssembly().GetName().Version.ToString(); });
            diagnostics.hostNumber = Read(delegate { return application.ControlledApplication.VersionNumber; });
            diagnostics.hostBuild = Read(delegate { return application.ControlledApplication.VersionBuild; });
            diagnostics.clrVersion = Read(delegate { return Environment.Version.ToString(); });
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (String.IsNullOrWhiteSpace(local)) return diagnostics;
                string directory = Path.Combine(local, "Bright.Vision", "Logs", "Revit-" + SafeSegment(diagnostics.hostNumber));
                Directory.CreateDirectory(directory);
                diagnostics.logPath = Path.Combine(directory, "startup-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff", CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N") + ".log");
                diagnostics.Write("startup", "started", null, null);
            }
            catch (Exception) { /* A diagnostic location must never prevent loading the ribbon. */ }
            return diagnostics;
        }

        internal void StartStage(string stage) { Stage = stage; Write(stage, "started", null, null); }
        internal void CompleteStage() { Write(Stage, "ok", null, null); }
        internal void Failure(Exception error) { Write(Stage, "failed", null, error); }
        internal void Warning(string stage, string detail, Exception error) { Write(stage, "warning", detail, error); }
        internal void Event(string stage, string status, string detail) { Write(stage, status, detail, null); }

        internal string LogDescription
        {
            get { return hasWritten ? "诊断日志：" + logPath : "诊断日志未能写入。"; }
        }

        private void Write(string stage, string status, string detail, Exception error)
        {
            if (String.IsNullOrEmpty(logPath)) return;
            try
            {
                var json = new StringBuilder("{\"schemaVersion\":1");
                Field(json, "timestampUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                Field(json, "stage", stage); Field(json, "status", status);
                Field(json, "pluginPath", pluginPath); Field(json, "pluginVersion", pluginVersion);
                Field(json, "hostNumber", hostNumber); Field(json, "hostBuild", hostBuild);
                Field(json, "clrVersion", clrVersion); Field(json, "entryLocation", EntryLocation);
                if (detail != null) Field(json, "detail", detail);
                if (error != null) { Field(json, "errorType", error.GetType().FullName); Field(json, "error", error.ToString()); }
                json.Append("}\n");
                File.AppendAllText(logPath, json.ToString(), new UTF8Encoding(false));
                hasWritten = true;
            }
            catch (Exception) { /* Preserve the application's result, including the first startup exception. */ }
        }

        private static string Read(Func<string> value)
        {
            try { return value() ?? "unavailable"; }
            catch (Exception) { return "unavailable"; }
        }

        private static string SafeSegment(string value)
        {
            var safe = new StringBuilder();
            foreach (char character in value)
            {
                if (safe.Length == 40) break;
                safe.Append((character >= '0' && character <= '9') || (character >= 'A' && character <= 'Z')
                    || (character >= 'a' && character <= 'z') || character == '.' || character == '-' || character == '_' ? character : '_');
            }
            return safe.Length == 0 ? "unavailable" : safe.ToString();
        }

        private static void Field(StringBuilder json, string key, string value)
        {
            json.Append(",\"").Append(key).Append("\":\"");
            foreach (char character in value ?? String.Empty)
            {
                switch (character)
                {
                    case '"': json.Append("\\\""); break;
                    case '\\': json.Append("\\\\"); break;
                    case '\b': json.Append("\\b"); break;
                    case '\f': json.Append("\\f"); break;
                    case '\n': json.Append("\\n"); break;
                    case '\r': json.Append("\\r"); break;
                    case '\t': json.Append("\\t"); break;
                    default:
                        if (character < 32) json.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                        else json.Append(character);
                        break;
                }
            }
            json.Append('"');
        }
    }
}
