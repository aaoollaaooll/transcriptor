using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Transcriptor.Services;

namespace Transcriptor;

/// <summary>
/// Guardado automático: la lista de documentos y su texto (con las correcciones a mano) se guardan
/// en esta computadora, dentro de la carpeta del usuario de Windows, para que no se pierdan al cerrar.
/// Nunca se guardan contraseñas. «Borrar todo» elimina la carpeta completa.
/// </summary>
public static class Sesion
{
    /// <summary>%LOCALAPPDATA%\Transcriptor\Sesion (no viaja a otras computadoras ni a la nube).</summary>
    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Transcriptor", "Sesion");

    /// <summary>En las pruebas y capturas automáticas no se toca la sesión de la persona.</summary>
    public static bool Enabled { get; set; } = true;

    const string ListFileName = "lista.json";
    static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };

    sealed class ListFile
    {
        public List<string> Ids { get; set; } = new();
        public string? SelectedId { get; set; }
    }

    sealed class DocFile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? FilePath { get; set; }
        public bool IsPdf { get; set; }
        public bool Pasted { get; set; }
        public string? FileStamp { get; set; }
        public bool NeedsPassword { get; set; }
        public DocState State { get; set; }
        public int TotalPages { get; set; }
        public string? EditedText { get; set; }
        public string? ErrorMessage { get; set; }
        public string? ErrorDetails { get; set; }
        public List<PageText> Pages { get; set; } = new();
    }

    // ------------------------------------------------------------------
    //  Cargar
    // ------------------------------------------------------------------

    public static (List<DocumentItem> Docs, string? SelectedId) Load()
    {
        var docs = new List<DocumentItem>();
        if (!Enabled) return (docs, null);
        ListFile? list;
        try
        {
            string path = Path.Combine(Folder, ListFileName);
            if (!File.Exists(path)) return (docs, null);
            list = JsonSerializer.Deserialize<ListFile>(File.ReadAllText(path), Json);
        }
        catch { return (docs, null); }
        if (list == null) return (docs, null);

        foreach (var id in list.Ids.Distinct())
        {
            var doc = TryLoadDoc(id);
            if (doc != null) docs.Add(doc);
        }
        return (docs, list.SelectedId);
    }

    static DocumentItem? TryLoadDoc(string id)
    {
        if (!IsSafeId(id)) return null;
        try
        {
            var f = JsonSerializer.Deserialize<DocFile>(File.ReadAllText(DocPath(id)), Json);
            if (f == null) return null;

            byte[]? bytes = null;
            if (f.Pasted)
            {
                string png = PastedPath(id);
                if (!File.Exists(png)) return null;
                bytes = File.ReadAllBytes(png);
            }

            var doc = new DocumentItem(new DocumentSource
            {
                FilePath = f.Pasted ? null : f.FilePath,
                Bytes = bytes,
                Name = f.Name,
                IsPdf = f.IsPdf,
            }, id)
            {
                TotalPages = f.TotalPages,
                EditedText = f.EditedText,
                ErrorMessage = f.ErrorMessage,
                ErrorDetails = f.ErrorDetails,
                NeedsPassword = f.NeedsPassword,
                FileStamp = f.FileStamp,
            };
            doc.Pages.AddRange(f.Pages.Where(p => p != null).OrderBy(p => p.Number));

            // Lo que se estaba leyendo al cerrar queda «detenido»: se sigue con «Continuar lectura».
            doc.State = f.State switch
            {
                DocState.Done => DocState.Done,
                DocState.Failed => DocState.Failed,
                _ when doc.TotalPages > 0 && doc.Pages.Count >= doc.TotalPages => DocState.Done,
                _ => DocState.Stopped,
            };
            doc.RefreshStatus();
            return doc;
        }
        catch { return null; } // un archivo dañado no debe impedir abrir el programa
    }

    // ------------------------------------------------------------------
    //  Guardar
    // ------------------------------------------------------------------

    public static void SaveList(IEnumerable<DocumentItem> docs, DocumentItem? selected)
    {
        if (!Enabled) return;
        var list = new ListFile { Ids = docs.Select(d => d.Id).ToList(), SelectedId = selected?.Id };
        WriteAtomic(Path.Combine(Folder, ListFileName), JsonSerializer.Serialize(list, Json));
    }

    public static void SaveDoc(DocumentItem doc)
    {
        if (!Enabled) return;
        var f = new DocFile
        {
            Id = doc.Id,
            Name = doc.Source.Name,
            FilePath = doc.Source.FilePath,
            IsPdf = doc.Source.IsPdf,
            Pasted = doc.Source.Bytes != null,
            FileStamp = doc.FileStamp,
            NeedsPassword = doc.NeedsPassword,
            State = doc.State,
            TotalPages = doc.TotalPages,
            EditedText = doc.EditedText,
            ErrorMessage = doc.ErrorMessage,
            ErrorDetails = doc.ErrorDetails,
            Pages = doc.Pages.ToList(),
        };
        if (doc.Source.Bytes is { } bytes && !File.Exists(PastedPath(doc.Id)))
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(PastedPath(doc.Id), bytes);
        }
        WriteAtomic(DocPath(doc.Id), JsonSerializer.Serialize(f, Json));
    }

    // ------------------------------------------------------------------
    //  Borrar
    // ------------------------------------------------------------------

    public static void DeleteDoc(DocumentItem doc)
    {
        if (!Enabled) return;
        TryDelete(DocPath(doc.Id));
        TryDelete(PastedPath(doc.Id));
    }

    /// <summary>Borra todo lo guardado (los archivos originales no se tocan).</summary>
    public static bool DeleteAll()
    {
        if (!Enabled) return true;
        try
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
            return true;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------

    /// <summary>Tamaño y fecha de modificación del archivo; sirve para notar si se reemplazó por otro.</summary>
    public static string? StampOf(string? path)
    {
        try
        {
            if (path == null) return null;
            var info = new FileInfo(path);
            return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : null;
        }
        catch { return null; }
    }

    static string DocPath(string id) => Path.Combine(Folder, id + ".json");
    static string PastedPath(string id) => Path.Combine(Folder, id + ".png");
    static bool IsSafeId(string id) => id.Length is > 0 and <= 64 && id.All(char.IsAsciiLetterOrDigit);

    static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Folder);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
