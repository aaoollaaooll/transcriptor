using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Transcriptor.Services;

namespace Transcriptor;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show("Ocurrió un error inesperado:\n\n" + ex.Exception.Message,
                "Transcriptor", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };

        var args = e.Args.ToList();

        // Carpeta de sesión distinta (solo para pruebas):  --sesion <carpeta>
        string? sessionDir = null;
        int si = args.IndexOf("--sesion");
        if (si >= 0 && si + 1 < args.Count)
        {
            sessionDir = Path.GetFullPath(args[si + 1]);
            args.RemoveRange(si, 2);
        }

        // Modo de prueba sin ventana:  Transcriptor.exe --prueba <archivo> <salida.txt>
        if (args.Count >= 3 && args[0] == "--prueba")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await RunTestAsync(args[1], args[2]);
            Shutdown(code);
            return;
        }

        bool capture = args.Count >= 2 && args[0] == "--captura";
        if (capture) Ajustes.NoGuardar = true;
        if (sessionDir != null) Sesion.Folder = sessionDir;
        Sesion.Enabled = !capture || sessionDir != null;

        // Si el programa ya está abierto, los archivos se mandan a esa ventana.
        if (!capture && !SingleInstance.TryBecomePrimary() && SingleInstance.SendToPrimary(args))
        {
            Shutdown();
            return;
        }

        var win = new MainWindow();
        MainWindow = win;
        SessionEnding += (_, _) => win.FlushSession(); // apagar la computadora con el programa abierto

        // Captura de la ventana para revisar el diseño:
        //   --captura <salida.png> [--elegir N] [--tamano 1320x840] [--pagina N]
        //             [--estado renglones|arrastrar|leyendo|aviso:<texto>…] [--mover 2:0,1:2] [--juntos si] <archivos…>
        if (capture)
        {
            var rest = args.Skip(2).ToList();
            int select = 0, page = 1;
            string state = "", moves = "", pdfOut = "", pdfSize = "carta";
            bool combined = false;
            win.SetCaptureSize(1320, 840);
            while (rest.Count >= 2 && rest[0].StartsWith("--"))
            {
                switch (rest[0])
                {
                    case "--elegir": select = int.Parse(rest[1]); break;
                    case "--estado": state = rest[1]; break;
                    case "--pagina": page = int.Parse(rest[1]); break;
                    case "--mover": moves = rest[1]; break;          // «2:0,1:2» (lugares desde 0)
                    case "--juntos": combined = rest[1] == "si"; break;
                    case "--pdf": pdfOut = rest[1]; break;             // crea un PDF con toda la lista
                    case "--hoja": pdfSize = rest[1]; break;           // carta | a4 | imagen
                    case "--tamano":
                        var wh = rest[1].Split('x');
                        win.SetCaptureSize(double.Parse(wh[0]), double.Parse(wh[1]));
                        break;
                }
                rest = rest.Skip(2).ToList();
            }

            win.Show();
            win.AddFiles(rest);
            if (state == "leyendo")
            {
                await win.WaitForFirstPageAsync();
            }
            else if (state is "detener" or "continuar")
            {
                await win.WaitForFirstPageAsync();
                win.StopForCapture();
                await win.WaitUntilIdleAsync();
                if (state == "continuar")
                {
                    win.ResumeForCapture();
                    await win.WaitUntilIdleAsync();
                }
                File.WriteAllText(args[1] + ".txt", win.TextForCapture(), new UTF8Encoding(false));
            }
            else
            {
                await win.WaitUntilIdleAsync();
                win.SelectIndex(select);
                if (state.StartsWith("pegar:"))
                {
                    win.PasteFileForCapture(state["pegar:".Length..]);
                    await win.WaitUntilIdleAsync();
                }
                if (state == "reanudar")
                {
                    win.ResumeForCapture();
                    await win.WaitUntilIdleAsync();
                }
            }
            if (moves.Length > 0) win.MoveForCapture(moves);
            if (pdfOut.Length > 0)
            {
                var made = await win.CreatePdfForCaptureAsync(pdfOut, pdfSize);
                File.WriteAllText(pdfOut + ".resultado.txt", made == null ? "ERROR"
                    : $"páginas={made.Pages} bytes={made.Bytes}\n" + string.Join("\n", made.Problems), new UTF8Encoding(false));
            }
            if (combined)
            {
                win.CombineForCapture();
                await Task.Delay(500);
            }
            await win.WaitForPreviewAsync();
            if (page > 1)
            {
                win.GoToPageForCapture(page);
                await win.WaitForPreviewAsync();
            }
            if (state == "renglones") win.ShowLinesModeForCapture();
            if (state == "arrastrar") win.ShowDropOverlayForCapture();
            if (state == "contraida") win.CollapseSidebarForCapture();
            if (state.StartsWith("editar:")) win.EditForCapture(state["editar:".Length..]);
            if (state == "borrar") win.ClearAllForCapture();
            if (state.StartsWith("aviso:")) win.ShowToastForCapture(state["aviso:".Length..]);
            await Task.Delay(state == "leyendo" ? 50 : 400);
            win.SaveSnapshot(args[1]);
            if (state == "flotantes") await win.SaveFloatingForCapture(Path.ChangeExtension(args[1], null));
            if (state == "dialogo-pdf") await win.SaveCreatePdfDialogForCapture(Path.ChangeExtension(args[1], null) + "-crear-pdf.png");
            if (combined || moves.Length > 0)
            {
                var utf8 = new UTF8Encoding(false);
                File.WriteAllText(args[1] + ".orden.txt", win.DocOrderForCapture(), utf8);
                File.WriteAllText(args[1] + ".pantalla.txt", win.TextForCapture(), utf8);
                File.WriteAllText(args[1] + ".exportado.txt", TextFormatter.ForExport(win.TextForCapture(), false), utf8);
            }
            if (sessionDir != null)
            {
                win.FlushSession();
                File.WriteAllText(args[1] + ".txt", win.TextForCapture(), new UTF8Encoding(false));
            }
            Shutdown();
            return;
        }

        win.Show();
        SingleInstance.Listen(win.ReceiveFromOtherInstance);
        if (args.Count > 0) win.AddFiles(args); // "Abrir con…" o arrastrar archivos sobre el ícono
    }

    static async Task<int> RunTestAsync(string input, string output)
    {
        try
        {
            string full = Path.GetFullPath(input);
            var source = new DocumentSource { FilePath = full, Name = Path.GetFileName(full), IsPdf = DocumentProcessor.IsPdf(full) };
            var pages = new List<PageText>();
            int total = 0;
            var watch = Stopwatch.StartNew();
            var progress = new SyncProgress(u =>
            {
                if (u is TotalPagesUpdate t) total = t.Total;
                if (u is PageDoneUpdate p) pages.Add(p.Page);
            });
            await DocumentProcessor.RunAsync(source, null, progress, (_, _) => Task.FromResult<string?>(null), CancellationToken.None);

            var sb = new StringBuilder();
            sb.AppendLine($"# {source.Name} — {total} página(s) — {watch.ElapsedMilliseconds} ms — OCR por página: " +
                          string.Join(",", pages.Select(p => p.FromOcr ? "sí" : "no")));
            string paragraphs = TextFormatter.Format(pages, total, new FormatOptions(Reflow: true, ApplyFixes: true));
            sb.AppendLine("## PÁRRAFOS");
            sb.AppendLine(paragraphs);
            sb.AppendLine();
            sb.AppendLine("## RENGLONES");
            sb.AppendLine(TextFormatter.Format(pages, total, new FormatOptions(Reflow: false, ApplyFixes: true)));
            sb.AppendLine();
            sb.AppendLine("## SIN CORRECCIONES");
            sb.AppendLine(TextFormatter.Format(pages, total, new FormatOptions(Reflow: true, ApplyFixes: false)));
            sb.AppendLine();
            sb.AppendLine("## AL COPIAR (sin separadores)");
            sb.AppendLine(TextFormatter.ForExport(paragraphs, includePageMarkers: false));
            File.WriteAllText(output, sb.ToString(), new UTF8Encoding(false));
            DocxWriter.Save(Path.ChangeExtension(output, ".docx"), TextFormatter.ForExport(paragraphs, includePageMarkers: false));
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(output, "ERROR: " + ex, new UTF8Encoding(false));
            return 1;
        }
    }

    sealed class SyncProgress(Action<ProcessUpdate> action) : IProgress<ProcessUpdate>
    {
        public void Report(ProcessUpdate value) => action(value);
    }
}
