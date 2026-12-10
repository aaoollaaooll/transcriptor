using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using Transcriptor.Services;

namespace Transcriptor;

/// <summary>
/// «Crear un PDF»: junta las fotos y PDFs de la lista en un solo PDF, en el orden de la lista.
/// Funciona aunque todavía no se hayan leído (usa los archivos originales).
/// </summary>
public partial class MainWindow
{
    bool _exporting;

    PdfPageSize SavedPageSize => Enum.TryParse(_ajustes.PdfPageSize, out PdfPageSize s) ? s : PdfPageSize.Carta;

    async void OnCreatePdfClick(object sender, RoutedEventArgs e)
    {
        if (_exporting || _docs.Count == 0) return;
        var choice = CrearPdfDialog.Ask(this, _docs.ToList(), SavedPageSize);
        if (choice == null) return;

        ApplyOrder(choice.Order); // el orden elegido ahí es también el de la lista
        _ajustes.PdfPageSize = choice.Size.ToString();
        _ajustes.Save();

        // El giro de las fotos de lado se conoce al leerlas: si aún no terminan, pueden quedar chuecas.
        int unread = choice.Included.Count(d => !d.Source.IsPdf && d.State is DocState.Waiting or DocState.Working);
        if (unread > 0 && !Confirm((unread == 1 ? "Una foto todavía se está leyendo." : $"{unread} fotos todavía se están leyendo.") +
                " Si alguna está de lado, quedará derecha en el PDF solo cuando termine de leerse.\n\n¿Crear el PDF de todos modos?"))
            return;

        // Los PDF con contraseña la necesitan para copiar sus páginas (nunca se guarda).
        foreach (var d in choice.Included.Where(d => d.Source.IsPdf && d.NeedsPassword && d.Password == null))
        {
            string? password = PasswordPrompt.Ask(this, d.DisplayName, wrongBefore: false);
            if (password != null) d.Password = password;
        }

        var first = choice.Included.FirstOrDefault(d => d.Source.FilePath != null) ?? choice.Included[0];
        var dlg = new SaveFileDialog
        {
            Title = "Guardar el PDF",
            Filter = "Documento PDF (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = DefaultPdfName(choice.Included),
            InitialDirectory = DefaultFolder(first),
        };
        if (dlg.ShowDialog(this) != true) return;

        string output = Path.GetFullPath(dlg.FileName);
        if (choice.Included.Any(d => string.Equals(d.Source.FilePath, output, StringComparison.OrdinalIgnoreCase)))
        {
            ShowNotice("Elige otro nombre: ese es uno de los archivos que se van a juntar.", NoticeKind.Error);
            return;
        }
        await CreatePdfAsync(choice.Included, output, choice.Size, askToOpen: true);
    }

    static string DefaultPdfName(IReadOnlyList<DocumentItem> docs)
    {
        if (docs.Count == 1)
        {
            string name = SafeName(Path.GetFileNameWithoutExtension(docs[0].DisplayName));
            return docs[0].Source.IsPdf ? name + " (copia).pdf" : name + ".pdf";
        }
        return "Documentos juntos.pdf";
    }

    async Task<PdfExportResult?> CreatePdfAsync(IReadOnlyList<DocumentItem> docs, string output, PdfPageSize size, bool askToOpen)
    {
        _exporting = true;
        UpdateCreatePdfButtons();
        var items = docs.Select(d => new PdfExportItem(
            d.Source, d.Password,
            d.Pages.GroupBy(p => p.Number).ToDictionary(g => g.Key, g => g.First().RotationDegrees))).ToList();
        var progress = new Progress<(int Done, int Total)>(p =>
            ShowNotice(p.Total == 1 ? "Creando el PDF…" : $"Creando el PDF… documento {Math.Min(p.Done + 1, p.Total)} de {p.Total}", NoticeKind.Info));
        try
        {
            var result = await Task.Run(() => PdfExporter.CreateAsync(items, output, size, progress, CancellationToken.None));
            string pages = result.Pages == 1 ? "1 página" : $"{result.Pages} páginas";
            string summary = $"Se creó «{Path.GetFileName(output)}»: {pages}, {SizeLabel(result.Bytes)}, en la carpeta «{FolderLabel(output)}».";
            ShowNotice($"PDF creado: {Path.GetFileName(output)} ({pages}).", result.Problems.Count > 0 ? NoticeKind.Warning : NoticeKind.Success);
            if (askToOpen)
            {
                string problems = result.Problems.Count == 0 ? ""
                    : "\n\nNo se pudieron agregar:\n• " + string.Join("\n• ", result.Problems);
                var answer = MessageBox.Show(this, summary + problems + "\n\n¿Quieres abrirlo para revisarlo?", "PDF creado",
                    MessageBoxButton.YesNo, result.Problems.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
                if (answer == MessageBoxResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo(output) { UseShellExecute = true }); }
                    catch { ShowNotice("No se pudo abrir el PDF. Búscalo en la carpeta donde lo guardaste.", NoticeKind.Error); }
                }
            }
            return result;
        }
        catch (UserFacingException ex) { ShowNotice(ex.Message, NoticeKind.Error); }
        catch (IOException) { ShowNotice("No se pudo guardar el PDF. Si está abierto en otro programa, ciérralo e intenta de nuevo.", NoticeKind.Error); }
        catch (UnauthorizedAccessException) { ShowNotice("No hay permiso para guardar en esa carpeta. Elige otra, por ejemplo «Documentos».", NoticeKind.Error); }
        catch (Exception) { ShowNotice("Ocurrió un problema al crear el PDF.", NoticeKind.Error); }
        finally
        {
            _exporting = false;
            UpdateCreatePdfButtons();
        }
        return null;
    }

    static string SizeLabel(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    void UpdateCreatePdfButtons()
    {
        bool can = _docs.Count > 0 && !_exporting;
        CreatePdfButton.IsEnabled = can;
        MenuCreatePdf.IsEnabled = can;
    }

    /// <summary>Acomoda la lista en el orden dado.</summary>
    void ApplyOrder(IReadOnlyList<DocumentItem> order)
    {
        bool changed = false;
        for (int i = 0; i < order.Count; i++)
        {
            int at = _docs.IndexOf(order[i]);
            if (at >= 0 && at != i)
            {
                _docs.Move(at, i);
                changed = true;
            }
        }
        if (changed) AfterReorder(Selected);
    }

    // ----- Para pruebas automáticas -----

    public Task<PdfExportResult?> CreatePdfForCaptureAsync(string output, string size) =>
        CreatePdfAsync(_docs.ToList(), Path.GetFullPath(output),
            size switch { "a4" => PdfPageSize.A4, "imagen" => PdfPageSize.ComoLaImagen, _ => PdfPageSize.Carta }, askToOpen: false);

    public async Task SaveCreatePdfDialogForCapture(string path)
    {
        var dialog = CrearPdfDialog.Create(this, _docs.ToList(), PdfPageSize.Carta, out _);
        dialog.Show();
        await Task.Delay(400);
        SaveElement((FrameworkElement)dialog.Content, path, System.Windows.Media.Brushes.White);
        dialog.Close();
    }
}
