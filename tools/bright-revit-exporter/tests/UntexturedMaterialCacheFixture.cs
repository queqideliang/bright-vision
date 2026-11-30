using System;
using BrightVision.Export;

internal static class UntexturedMaterialCacheFixture
{
    private static int checks;
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); checks++; }
    public static int Main()
    {
        try
        {
            string id;
            var cache = new UntexturedMaterialCache();
            Check(!cache.TryGet(1, 2, 3, .5, out id), "unknown appearance is a miss");
            cache.Remember(1, 2, 3, .5, "original-serializer-id");
            Check(cache.TryGet(1, 2, 3, .5, out id) && id == "original-serializer-id", "hit preserves original ID");
            Check(!cache.TryGet(1, 2, 4, .5, out id), "different RGB is not reused");
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(.5) + 1);
            Check(!cache.TryGet(1, 2, 3, next, out id), "adjacent double opacity is not rounded into a match");
            cache.Remember(1, 2, 3, .5, "replacement");
            Check(cache.TryGet(1, 2, 3, .5, out id) && id == "original-serializer-id", "existing ID is immutable");
            cache.Remember(0, 0, 0, 0, "positive-zero");
            Check(!cache.TryGet(0, 0, 0, BitConverter.Int64BitsToDouble(Int64.MinValue), out id), "signed zeros retain exact key identity");
            cache.Remember(0, 0, 0, Double.NaN, "invalid");
            cache.Remember(0, 0, 0, Double.PositiveInfinity, "invalid");
            Check(!cache.TryGet(0, 0, 0, Double.NaN, out id) && !cache.TryGet(0, 0, 0, Double.PositiveInfinity, out id), "nonfinite values cannot bypass serializer validation");
            cache = new UntexturedMaterialCache();
            for (int i = 0; i < UntexturedMaterialCache.MaximumEntries; i++)
                cache.Remember((byte)(i >> 8), (byte)i, 0, 1, i.ToString());
            cache.Remember(255, 255, 255, 1, "overflow");
            Check(cache.Count == UntexturedMaterialCache.MaximumEntries && cache.BudgetRejections == 1, "retained entries stay bounded");
            Check(!cache.TryGet(255, 255, 255, 1, out id), "budget rejection requests original resolution");
            Check(cache.TryGet(0, 0, 0, 1, out id) && id == "0", "budget rejection does not evict or corrupt prior output");
            Console.WriteLine("PASS " + checks + " exact appearance/cache boundary checks"); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
