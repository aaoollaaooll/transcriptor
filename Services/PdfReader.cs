using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PigPage = UglyToad.PdfPig.Content.Page;
using PigOptions = UglyToad.PdfPig.ParsingOptions;
using WinPdfDocument = Windows.Data.Pdf.PdfDocument;
using WinPdfRenderOptions = Windows.Data.Pdf.PdfPageRenderOptions;

namespace Transcriptor.Services;

/// <summary>
/// Lee PDFs página por página:
///  • si la página ya trae texto (PDF hecho en computadora), se copia tal cual — es exacto y rápido;
///  • si la página es una foto o un escaneo, se dibuja como imagen y se lee con el OCR.
/// </summary>
public static class PdfReader
{
    public static async Task ProcessAsync(
        string path,
        OcrEngine engine,
        IProgress<ProcessUpdate> progress,
        Func<string, bool, Task<string?>> askPassword,
        string? knownPassword,
        int startPage,
        CancellationToken ct)
    {
        byte[] bytes = DocumentProcessor.ReadAllBytesShared(path);
        string fileName = Path.GetFileName(path);

        string? password = knownPassword;
        WinPdfDocument? winDoc = null;
        bool wrongBefore = false;
        while (winDoc == null)
        {
            try
            {
                var stream = new MemoryStream(bytes).AsRandomAccessStream();
                winDoc = password == null
                    ? await WinPdfDocument.LoadFromStreamAsync(stream)
                    : await WinPdfDocument.LoadFromStreamAsync(stream, password);
            }
            catch (Exception ex) when (IsPasswordError(ex))
            {
                password = await askPassword(fileName, wrongBefore);
                if (password == null) throw new UserFacingException("Este PDF tiene contraseña y no se abrió.");
                wrongBefore = true;
            }
            catch (Exception ex)
            {
                throw new UserFacingException("No se pudo abrir este PDF. Puede estar dañado o no ser un PDF real.", ex);
            }
        }

        if (password != null) progress.Report(new PdfPasswordUpdate(password));

        PigDocument? pig = null;
        try { pig = PigDocument.Open(bytes, new PigOptions { UseLenientParsing = true, Password = password ?? string.Empty }); }
        catch { pig = null; } // si no se puede leer su texto, todas las páginas se leen con OCR

        using (pig)
        {
            int total = (int)winDoc.PageCount;
            progress.Report(new TotalPagesUpdate(total));
            for (int i = Math.Max(0, startPage - 1); i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new PageStartUpdate(i + 1));

                PageText? page = null;
                if (pig != null && i < pig.NumberOfPages)
                {
                    try { page = TryTextLayer(pig.GetPage(i + 1), i + 1); }
                    catch { page = null; }
                }
                page ??= await RenderAndRecognizeAsync(winDoc, i, engine, ct);
                progress.Report(new PageDoneUpdate(page));
            }
        }
    }

    /// <summary>Usa el texto que ya trae el PDF, si es suficiente y se ve bien.</summary>
    static PageText? TryTextLayer(PigPage page, int number)
    {
        var letters = page.Letters;
        int meaningful = letters.Count(l => !string.IsNullOrWhiteSpace(l.Value));
        if (meaningful < 30) return null;

        // Texto basura (tipos de letra mal codificados) → mejor leer la imagen.
        int weird = letters.Count(l => l.Value.Any(IsWeirdChar));
        if (weird > meaningful * 0.1) return null;

        // Página escaneada con apenas un encabezado de texto → leer la imagen.
        if (meaningful < 300 && HasBigImage(page)) return null;

        var words = NearestNeighbourWordExtractor.Instance.GetWords(letters).ToList();
        var paragraphs = new List<List<TextLine>>();
        try
        {
            var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
            var ordered = UnsupervisedReadingOrderDetector.Instance.Get(blocks);
            double pageHeight = page.Height;
            foreach (TextBlock block in ordered)
            {
                // Dentro de cada bloque se separan párrafos y listas con la misma lógica que en las fotos.
                var boxes = block.TextLines
                    .Select(l => new LineBox(l.Text,
                        l.BoundingBox.Left, pageHeight - l.BoundingBox.Top,
                        l.BoundingBox.Right, pageHeight - l.BoundingBox.Bottom))
                    .ToList();
                paragraphs.AddRange(LayoutBuilder.FromOcrLines(boxes));
            }
        }
        catch
        {
            paragraphs.Clear();
            var text = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page);
            foreach (var chunk in text.Replace("\r\n", "\n").Split("\n\n"))
                paragraphs.Add(chunk.Split('\n').Select(l => new TextLine(l, l)).ToList());
        }

        return new PageText { Number = number, FromOcr = false, Paragraphs = paragraphs };
    }

    static bool HasBigImage(PigPage page)
    {
        try
        {
            double pageArea = page.Width * page.Height;
            return page.GetImages().Any(img => img.BoundingBox.Width * img.BoundingBox.Height >= pageArea * 0.4);
        }
        catch { return false; }
    }

    static bool IsWeirdChar(char c) =>
        c == '�' || (c >= '' && c <= '') || (char.IsControl(c) && c != '\n' && c != '\r' && c != '\t');

    static async Task<PageText> RenderAndRecognizeAsync(WinPdfDocument doc, int index, OcrEngine engine, CancellationToken ct)
    {
        using var page = doc.GetPage((uint)index);
        double w = page.Size.Width, h = page.Size.Height;
        double scale = 3.0; // ≈ 290 puntos por pulgada: buena calidad para el OCR
        double maxSide = Math.Min(OcrEngine.MaxImageDimension, 4000);
        if (Math.Max(w, h) * scale > maxSide) scale = maxSide / Math.Max(w, h);

        var options = new WinPdfRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(w * scale)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(h * scale)),
            BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
        };

        using var stream = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(stream, options);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var frame = await decoder.GetFrameAsync(0);
        return await OcrService.RecognizeAsync(engine, frame, index + 1, ct);
    }

    internal static bool IsPasswordError(Exception ex)
    {
        uint hr = unchecked((uint)ex.HResult);
        return hr == 0x8007052B /* contraseña incorrecta */ || hr == 0x80070056 /* contraseña no válida */;
    }
}
