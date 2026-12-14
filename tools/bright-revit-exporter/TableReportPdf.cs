using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace BrightVision.Reports
{
    // The public data contract contains only text and rows. Reports for other
    // workflows can use the same paginator without referencing the Revit API.
    public sealed class ReportTable
    {
        public string Title { get; set; }
        public string[] Columns { get; set; }
        public int[] ColumnPercent { get; set; }
        public IEnumerable<string[]> Rows { get; set; }
    }
    public sealed class TableReport
    {
        public string Title { get; set; }
        public string Language { get; set; }
        public IEnumerable<string> Notes { get; set; }
        public IEnumerable<ReportTable> Tables { get; set; }
    }
    public static class TableReportPdf
    {
        public static void Export(TableReport report, string destination)
        {
            if (report == null) throw new ArgumentNullException("report");
            string browser = FindBrowser();
            string scratch = Path.Combine(Path.GetTempPath(),"BV-report-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            string html = Path.Combine(scratch,"report.html");
            string stage = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination)),".bv-" + Guid.NewGuid().ToString("N") + ".pdf");
            try {
                using (var writer = new StreamWriter(html,false,new UTF8Encoding(false))) Write(report,writer);
                var info = new ProcessStartInfo(browser, "--headless --disable-gpu --disable-extensions --disable-background-networking --no-first-run --no-pdf-header-footer --user-data-dir=\"" +
                    Path.Combine(scratch,"browser") + "\" --print-to-pdf=\"" + stage + "\" \"" + new Uri(html).AbsoluteUri + "\"") {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var process = Process.Start(info)) {
                    if (!process.WaitForExit(600000)) { process.Kill(); throw new IOException("PDF rendering timed out."); }
                    if (process.ExitCode != 0) throw new IOException("PDF rendering failed (" + process.ExitCode + ").");
                }
                using (var file = File.OpenRead(stage)) {
                    var header = new byte[5];
                    if (file.Read(header,0,5) != 5 || Encoding.ASCII.GetString(header) != "%PDF-") throw new InvalidDataException("Invalid PDF output.");
                }
                if (File.Exists(destination)) File.Replace(stage,destination,null); else File.Move(stage,destination);
            } finally {
                if (File.Exists(stage)) File.Delete(stage);
                try { Directory.Delete(scratch,true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        private static string FindBrowser()
        {
            foreach (string root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)})
                foreach (string relative in new[]{@"Microsoft\Edge\Application\msedge.exe",@"Google\Chrome\Application\chrome.exe"}) {
                    string candidate = Path.Combine(root,relative); if (File.Exists(candidate)) return candidate;
                }
            throw new FileNotFoundException("PDF 导出需要本机安装 Microsoft Edge 或 Google Chrome。");
        }
        private static string H(string text) { return WebUtility.HtmlEncode(text ?? ""); }
        private static void Write(TableReport report, TextWriter w)
        {
            w.Write("<!doctype html><html lang='"+H(report.Language)+"'><meta charset='utf-8'><title>"+H(report.Title)+"</title><style>");
            using (var stream = typeof(TableReportPdf).Assembly.GetManifestResourceStream("BrightVision.TableReport.css"))
            using (var reader = new StreamReader(stream, Encoding.UTF8)) w.Write(reader.ReadToEnd());
            w.Write("</style>");
            w.Write("<header><b>BRIGHT VISION</b><h1>"+H(report.Title)+"</h1></header>");
            foreach (string note in report.Notes) w.Write("<p>"+H(note)+"</p>");
            foreach (ReportTable table in report.Tables) {
                w.Write("<section><h2>"+H(table.Title)+"</h2><table>");
                if (table.ColumnPercent != null) {
                    if(table.ColumnPercent.Length!=table.Columns.Length || table.ColumnPercent.Any(p=>p<=0) || table.ColumnPercent.Sum()!=100)
                        throw new InvalidDataException("Invalid report column widths.");
                    w.Write("<colgroup>"); foreach(int percent in table.ColumnPercent) w.Write("<col style='width:"+percent+"%'>"); w.Write("</colgroup>");
                }
                w.Write("<thead><tr>");
                foreach (var col in table.Columns) w.Write("<th>"+H(col)+"</th>");
                w.Write("</tr></thead><tbody>");
                foreach (var row in table.Rows) {
                    if (row.Length != table.Columns.Length) throw new InvalidDataException("Invalid report row width.");
                    w.Write("<tr>"); foreach (var cell in row) w.Write("<td>"+H(cell)+"</td>"); w.Write("</tr>");
                }
                w.Write("</tbody></table></section>");
            }
            w.Write("</html>");
        }
    }
}
