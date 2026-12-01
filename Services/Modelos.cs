using System;
using System.Collections.Generic;
using System.Linq;

namespace Transcriptor.Services;

/// <summary>Un renglón de texto: como quedó corregido y como lo entregó el OCR (sin corregir).</summary>
public sealed record TextLine(string Text, string Raw)
{
    public string Get(bool applyFixes) => applyFixes ? Text : Raw;
}

/// <summary>El texto de una página, separado en párrafos y cada párrafo en renglones.</summary>
public sealed class PageText
{
    public int Number { get; init; }
    public List<List<TextLine>> Paragraphs { get; init; } = new();
    /// <summary>true si se leyó de una imagen (OCR); false si venía como texto dentro del PDF.</summary>
    public bool FromOcr { get; init; }
    /// <summary>Giro (0, 90, 180 o 270 grados) que hubo que aplicar para leerla. La vista previa usa el mismo.</summary>
    public int RotationDegrees { get; init; }

    public bool IsEmpty => Paragraphs.All(p => p.All(l => string.IsNullOrWhiteSpace(l.Text)));
}

/// <summary>De dónde viene un documento: un archivo o una imagen pegada.</summary>
public sealed class DocumentSource
{
    public string? FilePath { get; init; }
    public byte[]? Bytes { get; init; }
    public required string Name { get; init; }
    public bool IsPdf { get; init; }

    public string Extension => System.IO.Path.GetExtension(FilePath ?? "").ToLowerInvariant();
}

public abstract record ProcessUpdate;
public sealed record TotalPagesUpdate(int Total) : ProcessUpdate;
public sealed record PageStartUpdate(int Number) : ProcessUpdate;
public sealed record PageDoneUpdate(PageText Page) : ProcessUpdate;
/// <summary>El PDF se abrió con contraseña; se recuerda (solo en memoria) para mostrar sus páginas.</summary>
public sealed record PdfPasswordUpdate(string Password) : ProcessUpdate;

/// <summary>Error con un mensaje en español pensado para mostrarse tal cual.</summary>
public sealed class UserFacingException : Exception
{
    public UserFacingException(string message, Exception? inner = null) : base(message, inner) { }
}
