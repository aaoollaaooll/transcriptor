using System;
using System.IO;
using System.Text.Json;

namespace Transcriptor;

/// <summary>Preferencias que se recuerdan entre usos (tamaño de letra, formato, idioma).</summary>
public sealed class Ajustes
{
    public double FontSize { get; set; } = 18;
    public bool Reflow { get; set; } = true;
    public string? Language { get; set; }
    /// <summary>Incluir los separadores «—— Página N de M ——» al copiar y guardar.</summary>
    public bool IncludePageMarkers { get; set; }
    /// <summary>Corregir errores típicos del OCR en español («EI» → «El», etc.).</summary>
    public bool ApplyFixes { get; set; } = true;
    public bool ShowOriginal { get; set; } = true;
    public bool ShowList { get; set; } = true;
    /// <summary>Mostrar todos los documentos juntos, en el orden de la lista.</summary>
    public bool CombinedView { get; set; }
    /// <summary>Tamaño de hoja para las fotos al crear un PDF: Carta, A4 o ComoLaImagen.</summary>
    public string PdfPageSize { get; set; } = "Carta";

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Transcriptor", "ajustes.json");

    public static Ajustes Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Ajustes>(File.ReadAllText(FilePath)) ?? new Ajustes();
        }
        catch { /* archivo dañado: se usan los valores de siempre */ }
        return new Ajustes();
    }

    /// <summary>En el modo de capturas automáticas no se tocan las preferencias de la persona.</summary>
    public static bool NoGuardar { get; set; }

    public void Save()
    {
        if (NoGuardar) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* no es grave si no se puede guardar */ }
    }
}
