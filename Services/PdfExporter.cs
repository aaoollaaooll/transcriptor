using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Writer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PigOptions = UglyToad.PdfPig.ParsingOptions;
using WinPdfDocument = Windows.Data.Pdf.PdfDocument;
using WinPdfRenderOptions = Windows.Data.Pdf.PdfPageRenderOptions;

namespace Transcriptor.Services;

/// <summary>Tamaño de hoja para las páginas que vienen de fotos.</summary>
public enum PdfPageSize { Carta, A4, ComoLaImagen }

/// <summary>Un documento de la lista que va dentro del PDF. Rotations: giro que usó el OCR por página (1, 2…).</summary>
public sealed record PdfExportItem(DocumentSource Source, string? Password, IReadOnlyDictionary<int, int> Rotations);

public sealed record PdfExportResult(int Pages, IReadOnlyList<string> Problems, long Bytes);

/// <summary>
/// Junta fotos y PDFs en un solo PDF, en el orden dado. Todo se hace en esta computadora.
/// - Cada foto es una página, derecha (con el mismo giro que se usó para leerla) y centrada en la hoja.
/// - Los PDF se agregan con sus páginas tal como están (conservan su texto). Si alguna página no se
///   puede copiar, se agrega como imagen para que no falte.
/// </summary>
public static class PdfExporter
{
    /// <summary>Lado mayor máximo de cada foto dentro del PDF: buena calidad sin hacer el archivo enorme.</summary>
    const uint MaxImageSide = 3000;
    /// <summary>Una foto JPG así de chica o más se mete tal cual, sin volver a comprimirla.</summary>
    const uint KeepJpegUpTo = 3500;
    const double JpegQuality = 0.88;
    /// <summary>Resolución para las páginas de PDF que haya que agregar como imagen.</summary>
    const double FallbackDpi = 200;

    public static async Task<PdfExportResult> CreateAsync(
        IReadOnlyList<PdfExportItem> items, string outputPath, PdfPageSize size,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var problems = new List<string>();
        var opened = new List<PigDocument>();
        int pages = 0;
        try
        {
            using var builder = new PdfDocumentBuilder();
            builder.DocumentInformation.Title = Path.GetFileNameWithoutExtension(outputPath);
            builder.DocumentInformation.Creator = "Transcriptor";
            builder.DocumentInformation.Producer = "Transcriptor";

            for (int i = 0; i < items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((i, items.Count));
                var item = items[i];
                string name = item.Source.Name;
                try
                {
                    if (item.Source.Bytes == null && (item.Source.FilePath == null || !File.Exists(item.Source.FilePath)))
                    {
                        problems.Add($"«{name}»: no se encontró el archivo (¿se movió o se borró?)");
                        continue;
                    }
                    pages += item.Source.IsPdf
                        ? await AddPdfAsync(builder, item, opened, ct)
                        : await AddImageAsync(builder, item, size, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (UserFacingException ex) { problems.Add($"«{name}»: {ex.Message}"); }
                catch (Exception) { problems.Add($"«{name}»: no se pudo agregar"); }
            }

            if (pages == 0) throw new UserFacingException("No se pudo agregar ninguna página al PDF.");
            ct.ThrowIfCancellationRequested();
            byte[] pdf = builder.Build();

            string tmp = outputPath + ".tmp";
            await File.WriteAllBytesAsync(tmp, pdf, ct);
            File.Move(tmp, outputPath, overwrite: true);
            progress?.Report((items.Count, items.Count));
            return new PdfExportResult(pages, problems, pdf.LongLength);
        }
        finally
        {
            foreach (var d in opened) d.Dispose();
        }
    }

    // ------------------------------------------------------------------
    //  Fotos
    // ------------------------------------------------------------------

    static async Task<int> AddImageAsync(PdfDocumentBuilder builder, PdfExportItem item, PdfPageSize size, CancellationToken ct)
    {
        byte[] bytes = item.Source.Bytes ?? DocumentProcessor.ReadAllBytesShared(item.Source.FilePath!);
        var decoder = await DocumentProcessor.OpenImageAsync(item.Source, bytes);
        uint frames = DocumentProcessor.PageCount(decoder);
        int added = 0;
        for (uint f = 0; f < frames; f++)
        {
            ct.ThrowIfCancellationRequested();
            var frame = await decoder.GetFrameAsync(f);
            int rotation = item.Rotations.TryGetValue((int)f + 1, out int r) ? r : 0;

            byte[] jpeg;
            uint w, h;
            if (frames == 1 && await CanKeepJpegAsync(item.Source, frame, rotation))
            {
                (jpeg, w, h) = (bytes, frame.PixelWidth, frame.PixelHeight);
            }
            else
            {
                (jpeg, w, h) = await EncodeJpegAsync(frame, rotation, MaxImageSide);
            }

            var (pageW, pageH) = PageFor(size, w, h);
            var page = builder.AddPage(pageW, pageH);
            page.AddJpeg(jpeg, Fit(pageW, pageH, w, h));
            added++;
        }
        return added;
    }

    /// <summary>Un JPG derecho y de tamaño razonable se mete tal cual (sin perder calidad).</summary>
    static async Task<bool> CanKeepJpegAsync(DocumentSource source, BitmapFrame frame, int rotation)
    {
        if (rotation != 0 || source.Bytes != null || source.Extension is not (".jpg" or ".jpeg")) return false;
        if (Math.Max(frame.PixelWidth, frame.PixelHeight) > KeepJpegUpTo) return false;
        if (frame.BitmapPixelFormat is not (BitmapPixelFormat.Bgra8 or BitmapPixelFormat.Rgba8 or BitmapPixelFormat.Gray8)) return false;
        try
        {
            var props = await frame.BitmapProperties.GetPropertiesAsync(new[] { "System.Photo.Orientation" });
            if (props.TryGetValue("System.Photo.Orientation", out var o) && Convert.ToInt32(o.Value) is not (0 or 1)) return false;
        }
        catch { /* sin datos EXIF: está derecha */ }
        return true;
    }

    /// <summary>La imagen derecha (giro del EXIF y del OCR), sobre fondo blanco y como JPG.</summary>
    static async Task<(byte[] Jpeg, uint Width, uint Height)> EncodeJpegAsync(BitmapFrame frame, int rotation, uint maxSide)
    {
        var transform = new BitmapTransform { Rotation = OcrService.FromDegrees(rotation) };
        uint longSide = Math.Max(frame.PixelWidth, frame.PixelHeight);
        if (longSide > maxSide)
        {
            double s = (double)maxSide / longSide;
            transform.ScaledWidth = (uint)Math.Max(1, Math.Round(frame.PixelWidth * s));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Round(frame.PixelHeight * s));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        using var bitmap = await frame.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        OcrService.FlattenOnWhite(bitmap);

        using var stream = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(JpegQuality, Windows.Foundation.PropertyType.Single) },
        };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, options);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();

        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return (bytes, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight);
    }

    /// <summary>Tamaño de la hoja en puntos (1/72 de pulgada). Si la foto es apaisada, la hoja también.</summary>
    internal static (double W, double H) PageFor(PdfPageSize size, uint pxW, uint pxH)
    {
        bool landscape = pxW > pxH;
        (double a, double b) = size switch
        {
            PdfPageSize.A4 => (595.28, 841.89),
            PdfPageSize.Carta => (612.0, 792.0),
            _ => (0, 0),
        };
        if (size == PdfPageSize.ComoLaImagen)
        {
            double s = 792.0 / Math.Max(pxW, pxH); // del tamaño de la foto, con el lado mayor de una hoja carta
            return (pxW * s, pxH * s);
        }
        return landscape ? (b, a) : (a, b);
    }

    /// <summary>La foto lo más grande posible dentro de la hoja, sin deformarla y centrada.</summary>
    static PdfRectangle Fit(double pageW, double pageH, uint pxW, uint pxH)
    {
        double s = Math.Min(pageW / pxW, pageH / pxH);
        double w = pxW * s, h = pxH * s;
        double x = (pageW - w) / 2, y = (pageH - h) / 2;
        return new PdfRectangle(x, y, x + w, y + h);
    }

    // ------------------------------------------------------------------
    //  PDFs
    // ------------------------------------------------------------------

    static async Task<int> AddPdfAsync(PdfDocumentBuilder builder, PdfExportItem item, List<PigDocument> opened, CancellationToken ct)
    {
        byte[] bytes = DocumentProcessor.ReadAllBytesShared(item.Source.FilePath!);
        PigDocument? pig = null;
        try
        {
            pig = PigDocument.Open(bytes, new PigOptions { UseLenientParsing = true, Password = item.Password ?? string.Empty });
            opened.Add(pig);
        }
        catch (PdfDocumentEncryptedException ex)
        {
            throw new UserFacingException("tiene contraseña. Ábrelo en la lista y escríbela antes de crear el PDF.", ex);
        }
        catch
        {
            pig = null; // no se pudo entender su estructura: sus páginas se agregan como imagen
        }

        WinPdfDocument? windowsPdf = null;
        async Task<WinPdfDocument> WindowsPdf() => windowsPdf ??= await LoadWindowsPdfAsync(bytes, item.Password);

        int added = 0;
        if (pig != null)
        {
            for (int p = 1; p <= pig.NumberOfPages; p++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    builder.AddPage(pig, p);
                    added++;
                }
                catch
                {
                    var size = pig.GetPage(p);
                    await AddPdfPageAsImageAsync(builder, await WindowsPdf(), p, size.Width, size.Height);
                    added++;
                }
            }
            return added;
        }

        var doc = await WindowsPdf();
        for (int p = 1; p <= doc.PageCount; p++)
        {
            ct.ThrowIfCancellationRequested();
            await AddPdfPageAsImageAsync(builder, doc, p, null, null);
            added++;
        }
        return added;
    }

    static async Task<WinPdfDocument> LoadWindowsPdfAsync(byte[] bytes, string? password)
    {
        try
        {
            var stream = new MemoryStream(bytes).AsRandomAccessStream();
            return password == null
                ? await WinPdfDocument.LoadFromStreamAsync(stream)
                : await WinPdfDocument.LoadFromStreamAsync(stream, password);
        }
        catch (Exception ex) when (PdfReader.IsPasswordError(ex))
        {
            throw new UserFacingException("tiene contraseña. Ábrelo en la lista y escríbela antes de crear el PDF.", ex);
        }
    }

    /// <summary>Plan B: la página dibujada como imagen, del mismo tamaño que la original.</summary>
    static async Task AddPdfPageAsImageAsync(PdfDocumentBuilder builder, WinPdfDocument doc, int pageNumber, double? widthPt, double? heightPt)
    {
        using var page = doc.GetPage((uint)(pageNumber - 1));
        double w = widthPt ?? page.Size.Width * 72 / 96;   // Windows mide en píxeles de 1/96"
        double h = heightPt ?? page.Size.Height * 72 / 96;
        using var rendered = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(rendered, new WinPdfRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(w * FallbackDpi / 72)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(h * FallbackDpi / 72)),
            BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
        });
        var decoder = await BitmapDecoder.CreateAsync(rendered);
        var frame = await decoder.GetFrameAsync(0);
        var (jpeg, pxW, pxH) = await EncodeJpegAsync(frame, 0, uint.MaxValue);
        var pb = builder.AddPage(w, h);
        pb.AddJpeg(jpeg, Fit(w, h, pxW, pxH));
    }
}
