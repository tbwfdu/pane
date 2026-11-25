using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace WindowSill.App.Services;

/// <summary>JPEG and PNG bytes from the Mac (thumbnails, icons, the cursor) as XAML images. UI thread only.</summary>
public static class Images
{
    public static async Task<BitmapImage?> FromBytesAsync(byte[] bytes, int decodeWidth = 0)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var image = new BitmapImage();
            if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
            await image.SetSourceAsync(stream);
            return image;
        }
        catch (Exception) { return null; }   // a picture that does not decode is left out
    }
}
