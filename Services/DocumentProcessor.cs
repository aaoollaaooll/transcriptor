using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Transcriptor.Services;

public static class DocumentProcessor
{
    public static readonly string[] ImageExtensions =
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".dib", ".gif", ".tif", ".tiff",
        ".webp", ".heic", ".heif", ".avif", ".ico", ".jxr", ".wdp",
    };

    public static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool IsImage(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static bool IsSupported(string path) => IsPdf(path) || IsImage(path);

    public static async Task RunAsync(
        DocumentSource source,
        string? languageTag,
        IProgress<ProcessUpdate> progress,
        Func<string, bool, Task<string?>> askPassword,
        CancellationToken ct,
        string? knownPassword = null,
        int startPage = 1)
    {
        var engine = OcrService.CreateEngine(languageTag);
        if (source.FilePath != null && !File.Exists(source.FilePath))
            throw new UserFacingException("No se encontró el archivo. ¿Lo movieron o lo borraron?");

        if (source.IsPdf)
            await PdfReader.ProcessAsync(source.FilePath!, engine, progress, askPassword, knownPassword, startPage, ct);
        else
            await ProcessImageAsync(source, engine, progress, startPage, ct);
    }

    /// <summary>Abre una imagen con los códecs de Windows, con mensajes claros si falta alguno.</summary>
    public static async Task<BitmapDecoder> OpenImageAsync(DocumentSource source, byte[] bytes)
    {
        try
        {
            return await BitmapDecoder.CreateAsync(new MemoryStream(bytes).AsRandomAccessStream());
        }
        catch (Exception ex)
        {
            if (source.Extension is ".heic" or ".heif")
                throw new UserFacingException(
                    "Para abrir fotos HEIC (de iPhone) hay que instalar «Extensiones de imagen HEIF» " +
                    "desde Microsoft Store. Es gratis.", ex);
            if (source.Extension is ".avif")
                throw new UserFacingException(
                    "Para abrir imágenes AVIF hay que instalar «Extensión AV1 Video» desde Microsoft Store.", ex);
            throw new UserFacingException("No se pudo abrir esta imagen. Puede estar dañada.", ex);
        }
    }

    /// <summary>Los TIFF pueden traer varias páginas (escáneres); de los GIF animados solo se usa el primer cuadro.</summary>
    public static uint PageCount(BitmapDecoder decoder) =>
        decoder.DecoderInformation?.CodecId == BitmapDecoder.TiffDecoderId ? decoder.FrameCount : 1;

    static async Task ProcessImageAsync(DocumentSource source, OcrEngine engine, IProgress<ProcessUpdate> progress, int startPage, CancellationToken ct)
    {
        byte[] bytes = source.Bytes ?? ReadAllBytesShared(source.FilePath!);
        var decoder = await OpenImageAsync(source, bytes);

        uint frames = PageCount(decoder);
        progress.Report(new TotalPagesUpdate((int)frames));
        for (uint i = (uint)Math.Max(0, startPage - 1); i < frames; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(new PageStartUpdate((int)i + 1));
            var frame = await decoder.GetFrameAsync(i);
            var page = await OcrService.RecognizeAsync(engine, frame, (int)i + 1, ct);
            progress.Report(new PageDoneUpdate(page));
        }
    }

    /// <summary>Lee el archivo aunque otro programa lo tenga abierto.</summary>
    public static byte[] ReadAllBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }
}
