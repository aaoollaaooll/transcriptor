using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Transcriptor.Services;

/// <summary>
/// Reconocimiento de texto con el OCR que ya viene dentro de Windows.
/// Todo ocurre en la computadora: no se usa internet.
/// </summary>
public static class OcrService
{
    public static IReadOnlyList<Language> Languages => OcrEngine.AvailableRecognizerLanguages;

    public static OcrEngine CreateEngine(string? languageTag)
    {
        OcrEngine? engine = null;
        if (!string.IsNullOrEmpty(languageTag))
        {
            try
            {
                var lang = new Language(languageTag);
                if (OcrEngine.IsLanguageSupported(lang)) engine = OcrEngine.TryCreateFromLanguage(lang);
            }
            catch { /* etiqueta inválida: se usa la predeterminada */ }
        }

        if (engine == null)
        {
            var spanish = Languages.FirstOrDefault(l => l.LanguageTag.StartsWith("es", StringComparison.OrdinalIgnoreCase));
            if (spanish != null) engine = OcrEngine.TryCreateFromLanguage(spanish);
        }
        engine ??= OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null && Languages.Count > 0) engine = OcrEngine.TryCreateFromLanguage(Languages[0]);

        return engine ?? throw new UserFacingException(
            "Windows no tiene instalado ningún idioma para reconocer texto. " +
            "Ve a Configuración › Hora e idioma › Idioma y región, y agrega «Español» " +
            "(incluye «Reconocimiento óptico de caracteres»).");
    }

    /// <summary>
    /// Lee el texto de una imagen.
    ///  • Si parece estar de lado o de cabeza, prueba girándola.
    ///  • Si es chica, también la lee agrandada y se queda con la lectura más completa
    ///    (a veces agrandar recupera números perdidos; otras veces pierde alguna palabra).
    /// </summary>
    public static async Task<PageText> RecognizeAsync(OcrEngine engine, BitmapFrame frame, int pageNumber, CancellationToken ct)
    {
        uint max = OcrEngine.MaxImageDimension;
        uint longSide = Math.Max(frame.PixelWidth, frame.PixelHeight);
        double baseScale = longSide > max ? (double)max / longSide : 1;

        var rotation = BitmapRotation.None;
        var best = await RecognizeAtAsync(engine, frame, rotation, baseScale);
        int bestScore = Score(best, out int totalWords);

        if (bestScore < 12 || bestScore < totalWords * 0.6)
        {
            foreach (var r in new[] { BitmapRotation.Clockwise90Degrees, BitmapRotation.Clockwise270Degrees, BitmapRotation.Clockwise180Degrees })
            {
                ct.ThrowIfCancellationRequested();
                var attempt = await RecognizeAtAsync(engine, frame, r, baseScale);
                int score = Score(attempt, out _);
                if (score > bestScore * 1.5 + 4)
                {
                    best = attempt;
                    bestScore = score;
                    rotation = r;
                }
            }
        }

        if (longSide < MinLongSide && best.Lines.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            double upScale = Math.Min(Math.Min(MinLongSide / (double)longSide, MaxUpscale), (double)max / longSide);
            var bigger = await RecognizeAtAsync(engine, frame, rotation, upScale);
            if (Quality(bigger) > Quality(best)) best = bigger;
        }

        // Se guarda también el texto sin corregir, para poder desactivar las correcciones automáticas.
        bool spanish = engine.RecognizerLanguage.LanguageTag.StartsWith("es", StringComparison.OrdinalIgnoreCase);
        var boxes = best.Lines
            .Select(ToBox)
            .Select(b => spanish ? b with { Raw = b.Text, Text = SpanishFixes.Apply(b.Text) } : b)
            .ToList();
        return new PageText
        {
            Number = pageNumber,
            FromOcr = true,
            RotationDegrees = ToDegrees(rotation),
            Paragraphs = LayoutBuilder.FromOcrLines(boxes),
        };
    }

    public static int ToDegrees(BitmapRotation r) => r switch
    {
        BitmapRotation.Clockwise90Degrees => 90,
        BitmapRotation.Clockwise180Degrees => 180,
        BitmapRotation.Clockwise270Degrees => 270,
        _ => 0,
    };

    public static BitmapRotation FromDegrees(int degrees) => (((degrees % 360) + 360) % 360) switch
    {
        90 => BitmapRotation.Clockwise90Degrees,
        180 => BitmapRotation.Clockwise180Degrees,
        270 => BitmapRotation.Clockwise270Degrees,
        _ => BitmapRotation.None,
    };

    /// <summary>
    /// Las imágenes chicas se agrandan hasta este tamaño antes de leerlas.
    /// En pruebas, una foto con ruido perdía un monto ("$12,500.00") a 1800 px y lo leía bien entre 2400 y 3600 px.
    /// </summary>
    const int MinLongSide = 3000;
    const double MaxUpscale = 4.0;

    static async Task<OcrResult> RecognizeAtAsync(OcrEngine engine, BitmapFrame frame, BitmapRotation rotation, double scale)
    {
        var transform = new BitmapTransform { Rotation = rotation };
        if (Math.Abs(scale - 1) > 0.01)
        {
            transform.ScaledWidth = (uint)Math.Max(1, Math.Round(frame.PixelWidth * scale));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Round(frame.PixelHeight * scale));
            transform.InterpolationMode = scale > 1 ? BitmapInterpolationMode.Cubic : BitmapInterpolationMode.Fant;
        }

        using var bitmap = await frame.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);

        FlattenOnWhite(bitmap);
        return await engine.RecognizeAsync(bitmap);
    }

    /// <summary>Las partes transparentes (PNG, capturas) se vuelven blancas para que el texto se distinga.</summary>
    internal static void FlattenOnWhite(SoftwareBitmap bitmap)
    {
        int length = 4 * bitmap.PixelWidth * bitmap.PixelHeight;
        var buffer = new Windows.Storage.Streams.Buffer((uint)length);
        bitmap.CopyToBuffer(buffer);
        byte[] px = buffer.ToArray();
        bool changed = false;
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            byte a = px[i + 3];
            if (a == 255) continue;
            int add = 255 - a; // colores premultiplicados: color + (255 - alfa) = sobre fondo blanco
            px[i] = (byte)Math.Min(255, px[i] + add);
            px[i + 1] = (byte)Math.Min(255, px[i + 1] + add);
            px[i + 2] = (byte)Math.Min(255, px[i + 2] + add);
            px[i + 3] = 255;
            changed = true;
        }
        if (changed) bitmap.CopyFromBuffer(px.AsBuffer());
    }

    static LineBox ToBox(OcrLine line)
    {
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var w in line.Words)
        {
            var rc = w.BoundingRect;
            l = Math.Min(l, rc.X);
            t = Math.Min(t, rc.Y);
            r = Math.Max(r, rc.X + rc.Width);
            b = Math.Max(b, rc.Y + rc.Height);
        }
        if (l == double.MaxValue) l = t = r = b = 0;
        return new LineBox(line.Text, l, t, r, b);
    }

    static readonly Regex WordRx = new(@"^\p{P}*(\p{L}{2,})\p{P}*$", RegexOptions.Compiled);
    static readonly Regex NumberRx = new(@"^[\p{P}\p{Sc}]*\d[\d.,:/%\-]*[\p{P}]*$", RegexOptions.Compiled);
    const string Vowels = "aeiouyáéíóúàèìòùäëïöüâêîôûãõ";

    static bool LooksLikeWord(string text)
    {
        var m = WordRx.Match(text);
        return m.Success && m.Groups[1].Value.ToLowerInvariant().IndexOfAny(Vowels.ToCharArray()) >= 0;
    }

    /// <summary>Cuánto texto "creíble" (palabras y cifras) se reconoció. Sirve para comparar dos lecturas.</summary>
    static int Quality(OcrResult result)
    {
        int q = 0;
        foreach (var line in result.Lines)
            foreach (var word in line.Words)
                if (LooksLikeWord(word.Text) || NumberRx.IsMatch(word.Text))
                    q += word.Text.Length;
        return q;
    }

    /// <summary>Cuántas palabras "parecen palabras de verdad". Sirve para saber si la imagen está girada.</summary>
    static int Score(OcrResult result, out int totalWords)
    {
        int score = 0;
        totalWords = 0;
        foreach (var line in result.Lines)
        {
            foreach (var word in line.Words)
            {
                totalWords++;
                if (LooksLikeWord(word.Text)) score++;
            }
        }
        return score;
    }
}
