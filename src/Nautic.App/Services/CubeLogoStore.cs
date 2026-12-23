using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nautic.Core.Firmware;
using Nautic.Presentation.Services;

namespace Nautic.App.Services;

internal sealed class CubeLogoStore(string folder) : ICubeLogoStore
{
    public bool CanRenderText => LogoRenderer.Available;

    public (string? Name, CubeLogoProblem Problem) Import(string imagePath)
    {
        try
        {
            var file = new FileInfo(imagePath);
            if (!file.Exists || file.Length > CubeLogo.MaxFileBytes)
            {
                return (null, file.Exists ? CubeLogoProblem.TooLarge : CubeLogoProblem.Unreadable);
            }

            byte[] logo;
            using (var stream = file.OpenRead())
            {
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                var problem = CubeLogo.CheckSource(file.Length, frame.PixelWidth, frame.PixelHeight);
                if (problem != CubeLogoProblem.None)
                {
                    return (null, problem);
                }

                var (w, h) = CubeLogo.FitSize(frame.PixelWidth, frame.PixelHeight);
                BitmapSource scaled = new TransformedBitmap(frame, new ScaleTransform((double)w / frame.PixelWidth, (double)h / frame.PixelHeight));
                var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
                int width = bgra.PixelWidth, height = bgra.PixelHeight;
                var pixels = new byte[width * height * 4];
                bgra.CopyPixels(pixels, width * 4, 0);
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                }

                logo = CubeLogo.Center(pixels, width, height);
            }

            return (Save(logo), CubeLogoProblem.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException
            or ArgumentException or InvalidOperationException or OverflowException or OutOfMemoryException or System.Runtime.InteropServices.COMException)
        {
            return (null, CubeLogoProblem.Unreadable);
        }
    }

    public byte[]? Read(string name) => CubeLogo.Read(Path.Combine(folder, name));

    public CubeLogoRender Render(string text, Nautic.Core.Settings.RgbColor color)
    {
        var (pixels, composition) = LogoRenderer.Render(text, color);
        return new CubeLogoRender(pixels, composition.Problem, composition.Missing);
    }

    public string Save(byte[] logo)
    {
        ArgumentNullException.ThrowIfNull(logo);
        Directory.CreateDirectory(folder);
        string name = $"logo-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}{CubeLogo.Extension}";
        string target = Path.Combine(folder, name), temp = target + ".tmp";
        File.WriteAllBytes(temp, logo);
        File.Move(temp, target);
        return name;
    }
}
