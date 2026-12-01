using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Transcriptor.Services;

/// <summary>Cómo armar el texto: unir renglones en párrafos o no, y usar o no las correcciones automáticas.</summary>
public readonly record struct FormatOptions(bool Reflow, bool ApplyFixes);

/// <summary>Arma el texto final que se muestra, copia y guarda.</summary>
public static class TextFormatter
{
    static readonly string NL = Environment.NewLine;

    public const string EmptyPageNotice = "[Esta página no tiene texto que se pueda leer]";

    public static string PageMarker(int number, int total) => $"—— Página {number} de {total} ——";

    static readonly Regex MarkerRx = new(@"^—— Página (\d+) de (\d+) ——[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly Regex ListItemRx = new(@"^(\d{1,3}[.)]|[a-zA-Z][)]|[IVX]{1,4}[.)]|[•·▪◦\-–—*])\s", RegexOptions.Compiled);
    static readonly Regex WordsRx = new(@"\S+", RegexOptions.Compiled);
    static readonly Regex ManyBlankLinesRx = new(@"\n{3,}", RegexOptions.Compiled);

    public static string Format(IReadOnlyList<PageText> pages, int totalPages, FormatOptions options)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
            sb.Append(FormatPage(pages[i], totalPages, options, first: i == 0));
        return sb.ToString();
    }

    /// <summary>
    /// Texto de una sola página, listo para agregarse al final del documento.
    /// Juntar todas las páginas en orden da exactamente lo mismo que <see cref="Format"/>.
    /// Los documentos de varias páginas llevan un separador por página: sirve para orientarse y para
    /// que la imagen original siga al texto. Al copiar o guardar se quita, salvo que se pida conservarlo.
    /// </summary>
    public static string FormatPage(PageText page, int totalPages, FormatOptions options, bool first)
    {
        var sb = new StringBuilder();
        if (!first) sb.Append(NL).Append(NL);
        if (totalPages > 1) sb.Append(PageMarker(page.Number, totalPages)).Append(NL).Append(NL);

        if (page.IsEmpty)
        {
            sb.Append(EmptyPageNotice);
            return sb.ToString();
        }

        string? previous = null;
        foreach (var p in page.Paragraphs.Where(p => p.Any(l => !string.IsNullOrWhiteSpace(l.Text))))
        {
            string text = FormatParagraph(p, options);
            if (text.Length == 0) continue;
            if (previous != null)
            {
                // Los puntos de una lista ("1.", "2.", "•") van seguidos, sin renglón en blanco entre ellos.
                bool list = ListItemRx.IsMatch(previous.TrimStart()) && ListItemRx.IsMatch(text.TrimStart());
                sb.Append(list ? NL : NL + NL);
            }
            sb.Append(text);
            previous = text;
        }
        return sb.ToString();
    }

    public static string FormatParagraph(IReadOnlyList<TextLine> lines, FormatOptions options)
    {
        var texts = lines.Select(l => l.Get(options.ApplyFixes));
        if (!options.Reflow)
            return string.Join(NL, texts.Select(l => l.TrimEnd()).Where(l => l.Length > 0));

        var sb = new StringBuilder();
        foreach (var raw in texts)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (sb.Length == 0) { sb.Append(line); continue; }

            // "pala-" + "bra"  →  "palabra"
            if (sb.Length >= 2 && IsHyphen(sb[^1]) && char.IsLetter(sb[^2]) && char.IsLower(line[0]))
            {
                sb.Length--;
                sb.Append(line);
            }
            else if (ListItemRx.IsMatch(line))
            {
                sb.Append(NL).Append(line); // "1. …", "a) …", "• …" van en su propio renglón
            }
            else
            {
                sb.Append(' ').Append(line);
            }
        }
        return sb.ToString();
    }

    /// <summary>El texto tal como se copia o guarda: sin separadores de página, salvo que se pidan.</summary>
    public static string ForExport(string text, bool includePageMarkers)
    {
        if (includePageMarkers) return text;
        var lines = text.Replace("\r\n", "\n").Split('\n')
            .Where(l => !MarkerRx.IsMatch(l) && l.Trim() != EmptyPageNotice);
        string joined = ManyBlankLinesRx.Replace(string.Join("\n", lines), "\n\n").Trim('\n');
        return joined.Replace("\n", NL);
    }

    /// <summary>Palabras del texto, sin contar los separadores de página.</summary>
    public static int CountWords(string text) => WordsRx.Matches(ForExport(text, false)).Count;

    /// <summary>Dónde empieza cada página dentro del texto (posición del separador).</summary>
    public static List<(int Page, int Index)> FindPageMarkers(string text) =>
        MarkerRx.Matches(text).Select(m => (int.Parse(m.Groups[1].Value), m.Index)).ToList();

    static bool IsHyphen(char c) => c is '-' or '‐' or '­' or '¬';
}
