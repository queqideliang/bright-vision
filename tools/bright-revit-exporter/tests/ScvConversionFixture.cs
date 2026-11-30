using System;
using System.IO;
using System.Text;
using BrightVision.Export;

internal static class ScvConversionFixture
{
    private static int checks;
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
    private static void Throws<T>(Action action, string message) where T : Exception {
        bool threw = false; try { action(); } catch (T) { threw = true; } Require(threw, message);
    }
    private static void NoJobs(string directory) { Require(Directory.GetDirectories(directory, ".bv-scv-*").Length == 0, "Private conversion jobs must be removed."); }
    public static int Main(string[] args)
    {
        try {
            string converter = Path.GetFullPath(args[0]), source = Path.GetFullPath(args[1]), root = Path.GetFullPath(args[2]);
            Directory.CreateDirectory(root);
            string input = Path.Combine(root, "输入 & 模型.zip"); File.Copy(source, input);
            string original = ScvConversionRunner.Digest(input);
            const long limit = 512L * 1024 * 1024, memory = 4L * 1024 * 1024 * 1024;
            ScvConversionRunner.ValidateDirectory(converter); checks++;
            Throws<FileNotFoundException>(delegate { ScvConversionRunner.ValidateDirectory(root); }, "Missing runtime must fail before starting conversion.");
            string target = Path.Combine(root, "结果 & 模型.scv"); int stages = 0;
            ScvConversionResult result = ScvConversionRunner.ConvertWithDirectory(converter, input, target, limit, memory,
                delegate { return false; }, delegate(string stage) { Require(stage.StartsWith("正在转换 SCV"), "Report actual converter stages."); stages++; });
            Require(result.OutputPath == target && result.Bytes == new FileInfo(target).Length && result.Bytes > 4, "Actual bundled converter must create an SCV.");
            Require(File.ReadAllBytes(target)[0] == 80, "SCV must be a ZIP container.");
            Require(stages > 0, "Conversion progress must reach the caller.");
            Require(result.Warnings.Length > 0, "Experimental compatibility scope must reach the completion UI.");
            Require(ScvConversionRunner.Digest(input) == original, "Conversion must not change the BV ZIP."); NoJobs(root);
            string saved = ScvConversionRunner.Digest(target);
            Throws<IOException>(delegate { ScvConversionRunner.ConvertWithDirectory(converter, input, target, limit, memory, null, null); }, "Existing SCV must not be overwritten.");
            Require(ScvConversionRunner.Digest(target) == saved, "Existing output bytes must remain unchanged."); NoJobs(root);
            string small = Path.Combine(root, "too-small.scv");
            Throws<InvalidDataException>(delegate { ScvConversionRunner.ConvertWithDirectory(converter, input, small, 128, memory, null, null); }, "Output budget failure must be explicit.");
            Require(!File.Exists(small), "A failed conversion must not publish SCV."); NoJobs(root);
            string before = Path.Combine(root, "cancel-before.scv");
            Throws<OperationCanceledException>(delegate { ScvConversionRunner.ConvertWithDirectory(converter, input, before, limit, memory, delegate { return true; }, null); }, "Pre-cancel must stop before running helper.");
            Require(!File.Exists(before), "Pre-cancel must not publish SCV."); NoJobs(root);
            string during = Path.Combine(root, "cancel-during.scv"); bool cancel = false;
            Throws<OperationCanceledException>(delegate { ScvConversionRunner.ConvertWithDirectory(converter, input, during, limit, memory, delegate { return cancel; }, delegate { cancel = true; }); }, "Cancellation after helper progress must prevent publication.");
            Require(!File.Exists(during), "A cancelled helper must not publish its completed temporary output."); NoJobs(root);
            string race = Path.Combine(root, "concurrent.scv");
            Throws<IOException>(delegate { ScvConversionRunner.ConvertWithDirectory(converter, input, race, limit, memory, null,
                delegate { if (!File.Exists(race)) File.WriteAllText(race, "concurrent owner", Encoding.UTF8); }); }, "Final commit must refuse a concurrently created SCV.");
            Require(File.ReadAllText(race, Encoding.UTF8) == "concurrent owner", "Concurrent owner's file must survive."); NoJobs(root);
            Require(ScvConversionRunner.Digest(input) == original, "All failed and cancelled attempts must preserve source.");
            Require(ScvConversionRunner.Quote("path with space\\") == "\"path with space\\\\\"", "Windows trailing slash quoting.");
            Require(ScvConversionRunner.Quote("a\"b") == "\"a\\\"b\"", "Windows embedded quote escaping.");
            Console.WriteLine("PASS " + checks + " SCV bridge assertions; actual bundled Node converter; no Revit host or upload.");
            Console.WriteLine("Sample: " + target);
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
