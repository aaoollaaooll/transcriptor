using System;
using System.Collections.Generic;
using System.Linq;

namespace Transcriptor.Services;

/// <summary>Un renglón reconocido, con su posición en la imagen. <c>Raw</c> es el texto antes de corregirlo.</summary>
public readonly record struct LineBox(string Text, double Left, double Top, double Right, double Bottom, string? Raw = null)
{
    public double Height => Bottom - Top;
    public string RawText => Raw ?? Text;
}

/// <summary>
/// Convierte los renglones sueltos que entrega el OCR en párrafos,
/// usando la posición de cada renglón en la página.
/// </summary>
public static class LayoutBuilder
{
    public static List<List<TextLine>> FromOcrLines(IReadOnlyList<LineBox> raw)
    {
        var lines = MergeSameRow(raw.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList());
        var result = new List<List<TextLine>>();
        if (lines.Count == 0) return result;

        double h = Math.Max(1, Percentile(lines.Select(l => l.Height), 0.5));
        double right = Percentile(lines.Select(l => l.Right), 0.90);
        double left = Percentile(lines.Select(l => l.Left), 0.10);
        double width = Math.Max(h, right - left);

        // Distancia normal entre un renglón y el siguiente (depende del interlineado de cada documento).
        var pitches = new List<double>();
        for (int i = 1; i < lines.Count; i++)
        {
            double d = lines[i].Top - lines[i - 1].Top;
            if (d > h * 0.5 && d < h * 4) pitches.Add(d);
        }
        double pitch = pitches.Count >= 2 ? Percentile(pitches, 0.3) : h * 1.3;

        var current = new List<TextLine> { ToTextLine(lines[0]) };
        for (int i = 1; i < lines.Count; i++)
        {
            var prev = lines[i - 1];
            var line = lines[i];
            string prevText = prev.Text.TrimEnd();
            string text = line.Text.Trim();

            double gap = line.Top - prev.Bottom;
            double step = line.Top - prev.Top;
            double maxH = Math.Max(prev.Height, line.Height);
            double minH = Math.Min(prev.Height, line.Height);
            double missing = right - prev.Right; // cuánto le faltó al renglón anterior para llegar al margen

            bool newParagraph =
                (step > pitch * 1.35 && gap > h * 0.25)                   // más espacio del normal entre renglones
                || gap > h * 2                                            // espacio muy grande
                || line.Bottom < prev.Top                                 // subió: otra columna o zona
                || line.Left > prev.Left + h * 1.5                        // sangría
                || minH < maxH * 0.65                                     // cambio de tamaño de letra (título)
                || missing > width * 0.45                                 // el renglón anterior terminó muy pronto
                || (missing > width * 0.12 && EndsSentence(prevText))     // terminó una oración antes del margen
                || (missing > width * 0.25 && StartsNewItem(text));       // renglón corto y luego algo que empieza

            if (newParagraph)
            {
                result.Add(current);
                current = new List<TextLine>();
            }
            current.Add(ToTextLine(line));
        }
        result.Add(current);
        return result;
    }

    static TextLine ToTextLine(LineBox l) => new(l.Text.Trim(), l.RawText.Trim());

    /// <summary>Une pedazos que el OCR separó pero están en el mismo renglón (por ejemplo, tablas).</summary>
    static List<LineBox> MergeSameRow(List<LineBox> lines)
    {
        var res = new List<LineBox>();
        foreach (var l in lines)
        {
            if (res.Count > 0)
            {
                var p = res[^1];
                double overlap = Math.Min(p.Bottom, l.Bottom) - Math.Max(p.Top, l.Top);
                double minH = Math.Min(p.Height, l.Height);
                if (minH > 0 && overlap > minH * 0.5 && l.Left >= p.Right - minH * 0.5)
                {
                    string sep = l.Left - p.Right > minH * 2 ? "    " : " ";
                    res[^1] = new LineBox(p.Text.TrimEnd() + sep + l.Text.Trim(),
                        p.Left, Math.Min(p.Top, l.Top), l.Right, Math.Max(p.Bottom, l.Bottom),
                        p.RawText.TrimEnd() + sep + l.RawText.Trim());
                    continue;
                }
            }
            res.Add(l);
        }
        return res;
    }

    static bool EndsSentence(string s) =>
        s.Length > 0 && ".:;?!»\"”)".IndexOf(s[^1]) >= 0;

    static bool StartsNewItem(string s)
    {
        if (s.Length == 0) return false;
        char c = s[0];
        return char.IsUpper(c) || char.IsDigit(c) || "•·-–—*¿¡\"“«(".IndexOf(c) >= 0;
    }

    static double Percentile(IEnumerable<double> values, double p)
    {
        var arr = values.OrderBy(v => v).ToArray();
        if (arr.Length == 0) return 0;
        int idx = (int)Math.Round(p * (arr.Length - 1));
        return arr[Math.Clamp(idx, 0, arr.Length - 1)];
    }
}
