using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rebind.Views
{
    internal static class Konata
    {
        public static ImageSource Peace { get; } = Load("konata-peace.png");
        public static ImageSource Witch { get; } = Load("konata-witch.png");
        public static ImageSource Strawberry { get; } = Load("konata-strawberry.png");

        // Personal artwork is optional. The embedded mascot also works offline.
        private static ImageSource Load(string file)
        {
            try
            {
                using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Artwork", file));
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                NotSupportedException or FileFormatException or ArgumentException)
            {
                return new BitmapImage(new Uri("pack://application:,,,/konata2.png"));
            }
        }
    }
}
