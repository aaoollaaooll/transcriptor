using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinBitmapDecoder = Windows.Graphics.Imaging.BitmapDecoder;
using WinBitmapFrame = Windows.Graphics.Imaging.BitmapFrame;
using WinPdfDocument = Windows.Data.Pdf.PdfDocument;
using WinPdfRenderOptions = Windows.Data.Pdf.PdfPageRenderOptions;

namespace Transcriptor.Services;

/// <summary>
/// Dibuja una página del documento original para mostrarla junto al texto.
/// Usa el mismo giro que se usó para leerla, así la imagen y el texto coinciden.
/// </summary>
public static class PreviewService
{
    /// <summary>Tamaño máximo del lado mayor: suficiente para leer cifras al acercar, sin gastar mucha memoria.</summary>
    const uint MaxSide = 2200;

    /// <summary>Devuelve la página como imagen lista para WPF (congelada: se puede crear en segundo plano).</summary>
    public static async Task<BitmapSource> RenderAsync(DocumentSource source, int pageNumber, int rotationDegrees, string? password)
    {
        WinBitmapFrame frame;
        InMemoryRandomAccessStream? rendered = null;
        try
        {
            if (source.IsPdf)
            {
                byte[] bytes = DocumentProcessor.ReadAllBytesShared(source.FilePath!);
                var input = new MemoryStream(bytes).AsRandomAccessStream();
                var doc = password == null
                    ? await WinPdfDocument.LoadFromStreamAsync(input)
                    : await WinPdfDocument.LoadFromStreamAsync(input, password);
                using var page = doc.GetPage((uint)Math.Clamp(pageNumber - 1, 0, (int)doc.PageCount - 1));
                double w = page.Size.Width, h = page.Size.Height;
                double scale = MaxSide / Math.Max(w, h);
                rendered = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(rendered, new WinPdfRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(w * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(h * scale)),
                    BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
                });
                var decoder = await WinBitmapDecoder.CreateAsync(rendered);
                frame = await decoder.GetFrameAsync(0);
            }
            else
            {
                byte[] bytes = source.Bytes ?? DocumentProcessor.ReadAllBytesShared(source.FilePath!);
                var decoder = await DocumentProcessor.OpenImageAsync(source, bytes);
                uint index = (uint)Math.Clamp(pageNumber - 1, 0, (int)DocumentProcessor.PageCount(decoder) - 1);
                frame = await decoder.GetFrameAsync(index);
            }

            var transform = new BitmapTransform { Rotation = OcrService.FromDegrees(rotationDegrees) };
            uint longSide = Math.Max(frame.PixelWidth, frame.PixelHeight);
            if (longSide > MaxSide)
            {
                double s = (double)MaxSide / longSide;
                transform.ScaledWidth = (uint)Math.Max(1, Math.Round(frame.PixelWidth * s));
                transform.ScaledHeight = (uint)Math.Max(1, Math.Round(frame.PixelHeight * s));
                transform.InterpolationMode = BitmapInterpolationMode.Fant;
            }

            using var bitmap = await frame.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            OcrService.FlattenOnWhite(bitmap);

            int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
            var buffer = new Windows.Storage.Streams.Buffer((uint)(width * height * 4));
            bitmap.CopyToBuffer(buffer);
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, buffer.ToArray(), width * 4);
            result.Freeze();
            return result;
        }
        finally
        {
            rendered?.Dispose();
        }
    }
}
