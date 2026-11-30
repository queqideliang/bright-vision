using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using BrightVision.Export;
using BrightVision.Revit;

// 此夹具编译 RevitApp.cs 中原样提取的 ResolveMaterial，而不是复制一套待测实现。
// Autodesk 回调及附件解析用替身提供已解析路径；实际宿主/API 编译另行验证。
namespace BrightVision.Revit
{
    internal sealed class Document { }
    internal sealed class Color { internal byte Red = 1, Green = 2, Blue = 3; }
    internal sealed class MaterialNode
    {
        internal Color Color = new Color();
        internal double Transparency = .5;
        internal string Map;
    }
    internal sealed class ExportOptions { internal bool IncludeTextures; }
    internal sealed class ExportAttachments
    {
        internal int Calls;
        internal string ResolveTextureMap(Document document, MaterialNode node) { Calls++; return node.Map; }
    }
    internal sealed partial class ExportContext
    {
        internal readonly PackageWriter writer = new PackageWriter();
        internal readonly ExportOptions options = new ExportOptions();
        internal readonly ExportAttachments attachments = new ExportAttachments();
        internal readonly MaterialCache materialCache = new MaterialCache();
        internal readonly HashSet<string> texturedMaterials = new HashSet<string>(StringComparer.Ordinal);
        private long materialResolveCalls, materialResolveTicks;
        internal string Resolve(Document owner, MaterialNode node) { return ResolveMaterial(owner, node); }
    }
}
namespace BrightVision.Export
{
    internal sealed class PackageWriter
    {
        internal readonly Dictionary<string, string> Materials = new Dictionary<string, string>();
        internal int Writes;
        internal bool FailNextWrite;
        internal void AddMaterial(string id, Dictionary<string, object> value)
        {
            if (FailNextWrite) { FailNextWrite = false; throw new IOException("injected write failure"); }
            Writes++; Materials[id] = Json.Encode(value);
        }
        internal static Dictionary<string, object> Fields(params object[] pairs)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < pairs.Length; i += 2) result.Add((string)pairs[i], pairs[i + 1]);
            return result;
        }
        internal static string Hash(string value)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }
    }
}
internal static class MaterialCacheFixture
{
    private static int checks;
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); checks++; }

    private static void CallbackBehavior()
    {
        foreach (bool textures in new[] { false, true })
        {
            var context = new ExportContext(); context.options.IncludeTextures = textures;
            var node = new MaterialNode { Map = "texture/first.png" }; var document = new Document();
            string first = context.Resolve(document, node);
            for (int i = 0; i < 10000; i++) Check(context.Resolve(document, node) == first, "repeat callback changed material ID");
            Check(context.writer.Writes == 1 && context.materialCache.Hits == 10000, "repeated callback must write once in both texture modes");
            string expected = textures ? "{\"color\":\"#010203\",\"opacity\":0.5,\"map\":\"texture/first.png\"}" : "{\"color\":\"#010203\",\"opacity\":0.5}";
            Check(context.writer.Materials[first] == expected, "legacy material payload changed");
            Check(first == "m-" + PackageWriter.Hash(expected).Substring(0, 32), "legacy material ID changed");
            Check(context.texturedMaterials.Contains(first) == textures, "textured classification lost");
            Check(context.attachments.Calls == (textures ? 10001 : 0), "texture option was bypassed");
            // 不同文档/覆盖外观由附件层解析为不同路径；同色也不得合并贴图。
            node.Map = "texture/second.png";
            string second = context.Resolve(new Document(), node);
            Check((second != first) == textures, "distinct resolved texture was merged");
            node.Map = "texture/first.png";
            Check(context.Resolve(new Document(), node) == first, "identical final appearance should share across document contexts");
            node.Transparency = .75;
            Check(context.Resolve(document, node) != first, "callback transparency override ignored");
            node.Transparency = .5; node.Color.Red = 2;
            Check(context.Resolve(document, node) != first, "callback color override ignored");
        }
        var noOwner = new ExportContext(); noOwner.options.IncludeTextures = true;
        string plain = noOwner.Resolve(null, new MaterialNode { Map = "unused.png" });
        Check(noOwner.attachments.Calls == 0 && !noOwner.texturedMaterials.Contains(plain), "missing owner must retain legacy plain-color behavior");
        var failed = new ExportContext(); failed.writer.FailNextWrite = true;
        bool threw = false;
        try { failed.Resolve(null, new MaterialNode()); } catch (IOException) { threw = true; }
        Check(threw && failed.materialCache.Count == 0, "failed output cannot be admitted into cache");
        failed.Resolve(null, new MaterialNode());
        Check(failed.writer.Writes == 1 && failed.materialCache.Count == 1, "retry after failure must write material");
    }

    private static void KeyBoundaries()
    {
        var cache = new MaterialCache(); string id;
        cache.Remember(1, 2, 3, .5, "texture/a.png", "texture/b.png", "first");
        Check(cache.TryGet(1, 2, 3, .5, "texture/a.png", "texture/b.png", out id) && id == "first", "full appearance cache hit failed");
        Check(!cache.TryGet(1, 2, 3, .5, "texture/b.png", "texture/a.png", out id), "diffuse and bump roles must not be interchangeable");
        Check(!cache.TryGet(1, 2, 3, .5, "texture/A.png", "texture/b.png", out id), "package paths must use ordinal equality");
        Check(!cache.TryGet(1, 2, 3, .5, "texture/a.png", null, out id), "missing bump map cannot match a textured value");
        double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(.5) + 1);
        Check(!cache.TryGet(1, 2, 3, next, "texture/a.png", "texture/b.png", out id), "opacity must not be rounded");
        cache.Remember(1, 2, 3, .5, "texture/a.png", "texture/b.png", "replacement");
        Check(cache.TryGet(1, 2, 3, .5, "texture/a.png", "texture/b.png", out id) && id == "first", "existing output IDs are immutable");
        cache.Remember(0, 0, 0, 0, null, null, "positive-zero");
        Check(!cache.TryGet(0, 0, 0, BitConverter.Int64BitsToDouble(Int64.MinValue), null, null, out id), "signed zero identity lost");
        cache.Remember(0, 0, 0, 1, null, null, "missing-map");
        Check(!cache.TryGet(0, 0, 0, 1, "", null, out id), "absent map and empty map have different JSON semantics");
        cache.Remember(0, 0, 0, Double.NaN, null, null, "invalid");
        cache.Remember(0, 0, 0, Double.PositiveInfinity, null, null, "invalid");
        Check(!cache.TryGet(0, 0, 0, Double.NaN, null, null, out id) && !cache.TryGet(0, 0, 0, Double.PositiveInfinity, null, null, out id), "nonfinite numbers must reach serializer validation");
        cache = new MaterialCache();
        for (int i = 0; i < 10000; i++) cache.Remember((byte)(i >> 8), (byte)i, 0, 1, "map", null, i.ToString(CultureInfo.InvariantCulture));
        Check(cache.Count == 10000 && cache.TryGet(39, 15, 0, 1, "map", null, out id) && id == "9999", "materials beyond old 4096 cap must remain cached");
        Check(!new MaterialCache().TryGet(39, 15, 0, 1, "map", null, out id), "cache must not survive into another export");
    }

    public static int Main()
    {
        try { CallbackBehavior(); KeyBoundaries(); Console.WriteLine("PASS " + checks + " material callback/key assertions; actual ResolveMaterial body, API substitutes, no Revit host"); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
