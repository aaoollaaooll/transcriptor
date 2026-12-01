using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Transcriptor.Services;

/// <summary>
/// Corrige confusiones típicas del OCR en textos en español.
/// Solo se aplican reglas seguras: casos que nunca son correctos en español.
/// </summary>
public static class SpanishFixes
{
    // "EI inmueble" / "AI día" / "DeI mes"  →  "El" / "Al" / "Del"   (I mayúscula en lugar de l)
    // Solo si sigue una palabra en minúsculas, para no tocar siglas como «AI».
    static readonly Regex CapsWordRx = new(@"\b(E|A|De)I(?=\s+(\p{Ll}|I\p{Ll}))", RegexOptions.Compiled);

    // "deI", "papeI"  →  "del", "papel"   (una palabra en minúsculas nunca termina en I mayúscula)
    static readonly Regex TrailingIRx = new(@"\b(\p{Ll}+)I\b", RegexOptions.Compiled);

    // "Ia", "Ios"…  →  "la", "los"…
    static readonly Regex ArticleRx = new(@"\bI(a|as|o|os|e|es)\b", RegexOptions.Compiled);

    // "l. Primer punto"  →  "1. Primer punto"
    static readonly Regex ListOneRx = new(@"^l([.)])(?=\s)", RegexOptions.Compiled);

    // "en 10 sucesivo"  →  "en lo sucesivo"
    // Solo entre una preposición y una palabra que sigue a «lo» (nunca un verbo), para no tocar
    // referencias como «artículo 10 es…», «cláusula 10 que…» o «puntos 9 y 10 que…».
    static readonly Regex TenRx = new(@"(?<=\b(\p{L}+)\s)10(?=\s+(\p{L}+))", RegexOptions.Compiled);

    static readonly HashSet<string> BeforeLo = new(StringComparer.OrdinalIgnoreCase)
    {
        "en", "de", "por", "a", "con", "para", "sobre", "según", "conforme", "sin", "ante", "tras", "desde",
        "hasta", "todo",
    };

    static readonly HashSet<string> AfterLo = new(StringComparer.OrdinalIgnoreCase)
    {
        "que", "cual", "sucesivo", "anterior", "anteriormente", "dispuesto", "establecido", "mismo", "siguiente",
        "señalado", "previsto", "relativo", "expuesto", "antes", "demás", "contrario", "conducente", "conveniente",
        "posible", "referente", "necesario", "suficiente", "acordado", "pactado", "convenido", "estipulado",
        "mencionado", "indicado", "manifestado", "solicitado", "ordenado", "resuelto", "actuado", "largo", "tanto",
        "mejor", "peor", "único", "general", "particular", "propio", "cierto",
    };

    public static string Apply(string line)
    {
        if (string.IsNullOrEmpty(line)) return line;
        string s = line;
        s = CapsWordRx.Replace(s, m => m.Groups[1].Value + "l");
        s = TrailingIRx.Replace(s, m => m.Groups[1].Value + "l");
        s = ArticleRx.Replace(s, m => "l" + m.Groups[1].Value);
        s = ListOneRx.Replace(s, m => "1" + m.Groups[1].Value);
        s = TenRx.Replace(s, m =>
            BeforeLo.Contains(m.Groups[1].Value) && AfterLo.Contains(m.Groups[2].Value) ? "lo" : m.Value);
        return s;
    }
}
