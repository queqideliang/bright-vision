using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BrightVision.Civil;
using BrightVision.Revit;

internal static class CivilBasicSampleFixture
{
    private static void Render(Window window, string file, int width, int height)
    {
        FrameworkElement content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        RenderTargetBitmap image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(content); PngBitmapEncoder png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using (FileStream stream = File.Create(file)) png.Save(stream);
    }

    internal static void Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Expected historical snapshot and workspace output paths.");
        string output = args[1]; Directory.CreateDirectory(output);
        JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        CivilSnapshot snapshot = json.Deserialize<CivilSnapshot>(File.ReadAllText(args[0], Encoding.UTF8));
        if (snapshot == null || snapshot.Elements.Count != 414) throw new InvalidDataException("The reviewed historical sample must contain 414 native records.");
        snapshot.ModelTitle += " · 历史样例离线预览";
        long revision = snapshot.Revision;
        CivilQuantityWindow window = new CivilQuantityWindow(new CivilReadRequest { Scope = "project", PhaseId = "sample", DesignOptionId = "-1" },
            new List<CivilChoice> { new CivilChoice { Id = "sample", Label = snapshot.PhaseLabel } },
            new List<CivilChoice> { new CivilChoice { Id = "-1", Label = snapshot.DesignOptionLabel } },
            delegate { return snapshot; }, delegate { return revision; });
        window.RefreshSnapshot();
        if (!window.CheckFreshness() || window.IsVisible) throw new InvalidOperationException("Offscreen sample did not become a complete read-only result.");
        Dictionary<string, string> contents = window.BuildCurrentBasicContents();
        foreach (KeyValuePair<string, string> item in contents) File.WriteAllText(Path.Combine(output, item.Key), item.Value, new UTF8Encoding(true));
        window.ExportBasicPackage(Path.Combine(output, "BRIGHT-VISION-basic-sample.zip"));
        Render(window, Path.Combine(output, "overview-sample.png"), 1300, 900);
        Render(window, Path.Combine(output, "overview-compact.png"), 1050, 720);
        TabControl tabs = (TabControl)typeof(CivilQuantityWindow).GetField("tabs", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        tabs.SelectedIndex = 0;
        ComboBox groups = (ComboBox)typeof(CivilQuantityWindow).GetField("groupPicker", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        foreach (CivilChoice choice in groups.Items) if (choice.Id == "level") { groups.SelectedItem = choice; break; }
        Render(window, Path.Combine(output, "level-summary-sample.png"), 1300, 900);
        File.WriteAllText(Path.Combine(output, "sample-render.json"), json.Serialize(new { result = "PASS", scope = "Current production WPF and reports over a historical Revit 2020 native snapshot; not a new live host run",
            records = snapshot.Elements.Count, files = contents.Count, nativeDesktopInput = false, revitStarted = false, liveHostAcceptance = false, sourceSnapshot = args[0], capturedAtUtc = snapshot.CapturedAtUtc }), new UTF8Encoding(false));
        Console.WriteLine("PASS historical 414-record snapshot: current four-category overview, compact layout and seven-file report package; no Revit or desktop input.");
    }
}
