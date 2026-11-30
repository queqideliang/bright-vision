using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BrightVision.Revit
{
    internal static class Branding
    {
        internal static BitmapSource Icon(int size)
        {
            return Create("app", size);
        }

        internal static BitmapSource CommandIcon(string commandId, int size)
        {
            string symbol;
            switch (commandId)
            {
                case "BrightVision.Export": symbol = "export"; break;
                case "BrightVision.CivilQuantities": symbol = "quantities"; break;
                case "BrightVision.CivilWallTrial": symbol = "wall"; break;
                case "BrightVision.CivilWallJoins": symbol = "joins"; break;
                case "BrightVision.CheckUpdates": symbol = "updates"; break;
                case "BrightVision.Help": symbol = "help"; break;
                case "BrightVision.About": symbol = "about"; break;
                default: symbol = "app"; break;
            }
            return Create(symbol, size);
        }

        private static BitmapSource Create(string symbol, int size)
        {
            BitmapSource image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, BrandPixels.Create(symbol, size), size * 4);
            image.Freeze();
            return image;
        }
    }
}
