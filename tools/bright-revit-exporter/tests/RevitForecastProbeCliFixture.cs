using System;
using System.Globalization;
using System.IO;
using System.Text;

internal static class RevitForecastProbeCliFixture
{
    private static int Main(string[] args)
    {
        int checks = 0;
        try
        {
            RevitForecastProbeFixture.Run(delegate(bool condition, string message) {
                if (!condition) throw new InvalidOperationException(message);
                checks++;
            });
            File.WriteAllText(Path.Combine(args[0], "report.json"), "{\"result\":\"PASS\",\"assertions\":"
                + checks.ToString(CultureInfo.InvariantCulture)
                + ",\"scope\":\"Pure probe adapter with fake Revit types; no Revit host, native API, UI, user model or history\"}", new UTF8Encoding(false));
            Console.WriteLine("PASS " + checks + " forecast probe assertions; no Revit host or UI.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
