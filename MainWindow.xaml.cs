using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Transcriptor.Services;

namespace Transcriptor;

public partial class MainWindow : Window
{
    sealed record LangItem(string Tag, string Name);
    enum NoticeKind { Success, Info, Warning, Error }

    const double MinFont = 12, MaxFont = 40;
    const double MinZoom = 0.5, MaxZoom = 4;
    const int PreviewCacheSize = 6;
    static readonly CultureInfo Es = new("es-MX");

    readonly ObservableCollection<DocumentItem> _docs = new();
    readonly Ajustes _ajustes = Ajustes.Load();
    readonly DispatcherTimer _noticeTimer = new();
    readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1.2) };
    readonly HashSet<DocumentItem> _dirty = new();
    readonly LinkedList<(DocumentItem Doc, int Page, int Rotation, BitmapSource Image)> _previewCache = new();
    List<LangItem> _languages = new();
    string? _languageTag;
    DocumentItem? _shownDoc;
    bool _processing, _settingText, _ignoreFormatChange, _syncFromOriginal, _noticeActive, _dropAllowed, _listDirty, _saveFailed;
    int _pasteCount, _previewRequest;
    double _zoom = 1;
    Point? _panStart;
    double _panH, _panV;
    Task _previewTask = Task.CompletedTask;
    TaskCompletionSource? _idle;
    GridLength _originalWidth = new(2, GridUnitType.Star);

    public MainWindow()
    {
        InitializeComponent();
        DocList.ItemsSource = _docs;
        _docs.CollectionChanged += (_, _) => { Renumber(); UpdateListChrome(); MarkListDirty(); ScheduleCombinedRebuild(); };
        _noticeTimer.Tick += (_, _) => EndNotice();
        _syncTimer.Tick += (_, _) => { _syncTimer.Stop(); SyncOriginalToText(); };
        _saveTimer.Tick += (_, _) => SaveSession();
        _combineTimer.Tick += (_, _) => OnCombineTimer();
        BuildDocListMenu();
        TextOut.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnTextScrolled));
        TextOut.PreviewMouseWheel += OnTextMouseWheel;

        _ignoreFormatChange = true;
        (_ajustes.Reflow ? ParagraphMode : LinesMode).IsChecked = true;
        _ignoreFormatChange = false;
        ApplyTextWrapping();
        SetFont(_ajustes.FontSize, save: false);
        FitToScreen();
        LoadLanguages();
        ApplySidebarMode();
        ApplyOriginalVisibility();
        RestoreSession();
        _combined = _ajustes.CombinedView && _docs.Count >= 2;
        UpdateListChrome();
        ShowSelected();
    }

    bool Reflow => ParagraphMode.IsChecked == true;
    FormatOptions Fmt => new(Reflow, _ajustes.ApplyFixes);
    DocumentItem? Selected => DocList.SelectedItem as DocumentItem;
    static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width * 0.94);
        Height = Math.Min(Height, area.Height * 0.94);
        if (area.Width < 1400 || area.Height < 800) WindowState = WindowState.Maximized;
    }

    // =====================================================================
    //  Idioma
    // =====================================================================

    void LoadLanguages()
    {
        _languages = OcrService.Languages.Select(l => new LangItem(l.LanguageTag, Capitalize(l.DisplayName))).ToList();
        var chosen = _languages.FirstOrDefault(i => i.Tag == _ajustes.Language)
                     ?? _languages.FirstOrDefault(i => i.Tag.StartsWith("es", StringComparison.OrdinalIgnoreCase))
                     ?? _languages.FirstOrDefault();
        _languageTag = chosen?.Tag;
        ShowLanguageName(chosen?.Name ?? "Sin idioma de OCR");
        LanguageButton.IsEnabled = _languages.Count > 0;

        if (_languages.Count == 0)
        {
            Loaded += (_, _) => MessageBox.Show(this,
                "Windows no tiene instalado ningún idioma para reconocer texto en imágenes.\n\n" +
                "Ve a Configuración › Hora e idioma › Idioma y región, agrega «Español (México)» " +
                "y asegúrate de que incluya «Reconocimiento óptico de caracteres». Después vuelve a abrir este programa.\n\n" +
                "Los PDFs hechos en computadora sí se pueden leer mientras tanto.",
                "Falta un idioma", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void OnLanguageClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = _ajustes.ShowList ? PlacementMode.Top : PlacementMode.Right };        foreach (var lang in _languages)
        {
            var item = new MenuItem { Header = lang.Name, IsCheckable = true, IsChecked = lang.Tag == _languageTag };
            item.Click += (_, _) => SetLanguage(lang);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void SetLanguage(LangItem lang)
    {
        if (lang.Tag == _languageTag) return;
        _languageTag = lang.Tag;
        ShowLanguageName(lang.Name);
        _ajustes.Language = lang.Tag;
        _ajustes.Save();
        if (_docs.Any(d => d.IsFinished))
            ShowNotice($"Los próximos documentos se leerán en {lang.Name}. Para uno ya leído, usa Más › Volver a leer.", NoticeKind.Info);
    }

    void ShowLanguageName(string name)
    {
        LanguageText.Text = name;
        LanguageButton.ToolTip = $"Idioma de los documentos: {name}. Clic para cambiarlo.";
    }

    static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Es) + s[1..];

    // =====================================================================
    //  Agregar documentos
    // =====================================================================

    public void AddFiles(IEnumerable<string> paths)
    {
        DocumentItem? first = null;
        var skipped = new List<string>();
        var incoming = ExpandPaths(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Windows entrega los archivos elegidos o arrastrados en un orden raro (primero el que tenía el foco):
        // se acomodan por nombre, como en el Explorador. Después se pueden reordenar a mano.
        if (incoming.Count > 1) incoming.Sort((a, b) => NaturalCompare(NaturalKey(a), NaturalKey(b)));
        foreach (var path in incoming)
        {
            if (!DocumentProcessor.IsSupported(path))
            {
                skipped.Add(Path.GetFileName(path));
                continue;
            }
            var existing = _docs.FirstOrDefault(d => string.Equals(d.Source.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                // Ya estaba en la lista. Si el archivo cambió (p. ej. un escaneo nuevo con el mismo nombre)
                // o la vez pasada falló, se vuelve a leer.
                bool changed = existing.FileStamp != null && Sesion.StampOf(path) is { } now && now != existing.FileStamp;
                bool idle = existing.State is not (DocState.Working or DocState.Waiting);
                if (idle && (changed || existing.State == DocState.Failed)
                    && (existing.EditedText == null || Confirm($"«{existing.DisplayName}» cambió desde que se leyó.\n\n" +
                        "¿Leerlo de nuevo? Se perderán las correcciones que le hiciste a mano.")))
                {
                    existing.Reset();
                    InvalidatePreview(existing);
                    MarkDirty(existing);
                    if (existing == _shownDoc) _shownDoc = null;
                }
                first ??= existing;
                continue;
            }
            var doc = new DocumentItem(new DocumentSource
            {
                FilePath = path,
                Name = Path.GetFileName(path),
                IsPdf = DocumentProcessor.IsPdf(path),
            });
            doc.RefreshStatus();
            _docs.Add(doc);
            first ??= doc;
        }

        if (first != null)
        {
            DocList.SelectedItem = first;
            DocList.ScrollIntoView(first);
            if (_combined)
            {
                _combineTimer.Stop();
                ShowCombined(scrollTo: first);
            }
            else if (_shownDoc == null) ShowSelected();
        }
        if (skipped.Count == 1)
            ShowNotice($"Se omitió «{skipped[0]}»: no es una foto ni un PDF.", NoticeKind.Warning);
        else if (skipped.Count > 1)
            ShowNotice($"Se omitieron {skipped.Count} archivos que no son fotos ni PDF.", NoticeKind.Warning);
        StartQueue();
    }

    static IEnumerable<string> ExpandPaths(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                List<string> files;
                try
                {
                    files = Directory.EnumerateFiles(p)
                        .Where(DocumentProcessor.IsSupported)
                        .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
                }
                catch { continue; }
                foreach (var f in files) yield return f;
            }
            else if (File.Exists(p))
            {
                yield return Path.GetFullPath(p);
            }
        }
    }

    void AddPastedImage(byte[] png)
    {
        _pasteCount++;
        var doc = new DocumentItem(new DocumentSource { Bytes = png, Name = $"Imagen pegada {_pasteCount}" });
        doc.RefreshStatus();
        _docs.Add(doc);
        DocList.SelectedItem = doc;
        DocList.ScrollIntoView(doc);
        if (_combined)
        {
            _combineTimer.Stop();
            ShowCombined(scrollTo: doc);
        }
        StartQueue();
    }

    // =====================================================================
    //  Cola de lectura: un documento a la vez, en segundo plano
    // =====================================================================

    async void StartQueue()
    {
        if (_processing) return;
        _processing = true;
        try
        {
            DocumentItem? doc;
            while ((doc = _docs.FirstOrDefault(d => d.State == DocState.Waiting)) != null)
                await ProcessAsync(doc);
        }
        finally
        {
            _processing = false;
            RefreshStatusBar();
            _idle?.TrySetResult();
        }
    }

    async Task ProcessAsync(DocumentItem doc)
    {
        bool resume = doc.Pages.Count > 0; // «Continuar lectura» después de detenerla
        var cts = new CancellationTokenSource();
        doc.Cts = cts;
        doc.StopRequested = false;
        if (!resume)
        {
            doc.Pages.Clear();
            doc.TotalPages = 0;
            doc.EditedText = null;
            doc.FileStamp = Sesion.StampOf(doc.Source.FilePath);
        }
        doc.Progress = resume ? (double)doc.Pages.Count / Math.Max(1, doc.KnownPages) : 0.03;
        doc.State = DocState.Working;
        doc.RefreshStatus();
        if (doc == Selected) RefreshChrome();
        ScheduleCombinedRebuild();

        string? lang = _languageTag;
        string? password = doc.Password;
        int startPage = doc.Pages.Count + 1;
        var progress = new Progress<ProcessUpdate>(u => OnUpdate(doc, cts, u));
        Func<string, bool, Task<string?>> askPassword = (name, wrong) =>
            Dispatcher.InvokeAsync(() => PasswordPrompt.Ask(this, name, wrong)).Task;

        try
        {
            await Task.Run(() => DocumentProcessor.RunAsync(doc.Source, lang, progress, askPassword, cts.Token, password, startPage));
            if (doc.Cts != cts || !_docs.Contains(doc)) return;
            if (cts.IsCancellationRequested && doc.StopRequested && doc.Pages.Count < doc.KnownPages) MarkStopped(doc);
            else
            {
                doc.Progress = 1;
                doc.State = DocState.Done;
                doc.RefreshStatus();
            }
        }
        catch (OperationCanceledException)
        {
            if (doc.Cts != cts || !_docs.Contains(doc)) return;
            MarkStopped(doc);
        }
        catch (Exception ex)
        {
            if (doc.Cts != cts || !_docs.Contains(doc)) return;
            var inner = ex.InnerException ?? ex;
            string message = ex is UserFacingException ? ex.Message : "Ocurrió un problema inesperado al leerlo.";
            if (resume && doc.Pages.Count > 0)
            {
                // Al continuar una lectura no se pierde lo que ya se había leído.
                MarkStopped(doc);
                ShowNotice($"No se pudo continuar la lectura: {message}", NoticeKind.Error);
            }
            else
            {
                doc.ErrorMessage = message;
                doc.ErrorDetails = $"{inner.GetType().Name}: {inner.Message}";
                doc.State = DocState.Failed;
                doc.RefreshStatus();
            }
        }
        MarkDirty(doc);
        if (doc == Selected) RefreshChrome();
        RefreshStatusBar();
        ScheduleCombinedRebuild();
    }

    static void MarkStopped(DocumentItem doc)
    {
        doc.Progress = 0;
        doc.State = doc.TotalPages > 0 && doc.Pages.Count >= doc.TotalPages ? DocState.Done : DocState.Stopped;
        doc.RefreshStatus();
    }

    void OnUpdate(DocumentItem doc, CancellationTokenSource cts, ProcessUpdate update)
    {
        if (doc.Cts != cts || !_docs.Contains(doc)) return;
        bool selected = !_combined && doc == Selected; // su texto es el que se ve
        bool viewed = doc == ViewDoc;                   // su original es el que se ve
        switch (update)
        {
            case PdfPasswordUpdate p:
                doc.Password = p.Password;
                doc.NeedsPassword = true;
                break;

            case TotalPagesUpdate t:
                doc.TotalPages = t.Total;
                doc.RefreshStatus();
                if (selected) UpdateHeader(doc);
                if (viewed)
                {
                    UpdatePageNav(doc);
                    if (OriginalImage.Source == null) RequestPreview(doc);
                }
                break;

            case PageStartUpdate s:
                doc.Progress = Math.Max(doc.Progress, (s.Number - 1 + 0.3) / Math.Max(1, doc.KnownPages));
                doc.RefreshStatus();
                if (selected)
                {
                    UpdateWorkingHint(doc);
                    RefreshStatusBar();
                }
                break;

            case PageDoneUpdate p:
                bool first = doc.Pages.Count == 0;
                doc.Pages.Add(p.Page);
                doc.Progress = (double)doc.Pages.Count / Math.Max(1, doc.KnownPages);
                doc.RefreshStatus();
                string chunk = TextFormatter.FormatPage(p.Page, doc.KnownPages, Fmt, first);
                if (doc.EditedText != null) doc.EditedText += chunk;
                if (p.Page.RotationDegrees != 0) InvalidatePreview(doc);
                MarkDirty(doc);
                if (selected)
                {
                    AppendText(chunk);
                    UpdateWorkingHint(doc);
                    UpdateFooter();
                    UpdateActionButtons();
                    RefreshStatusBar();
                }
                if (viewed && doc.ViewPage == p.Page.Number && p.Page.RotationDegrees != 0) RequestPreview(doc);
                ScheduleCombinedRebuild();
                break;
        }
    }

    // =====================================================================
    //  Mostrar el documento elegido
    // =====================================================================

    void OnDocSelected(object sender, SelectionChangedEventArgs e)
    {
        MarkListDirty();
        if (_syncingSelection) return;
        if (_combined)
        {
            // En «Todos juntos» la lista funciona como índice: lleva el texto a ese documento.
            if (Selected is { } doc) ScrollToDocInCombined(doc);
            RefreshChrome();
            return;
        }
        ShowSelected();
    }

    /// <summary>Muestra el documento elegido completo: texto, original y controles.</summary>
    void ShowSelected()
    {
        CheckCombinedStillValid();
        if (_combined)
        {
            ShowCombined(keepScroll: true);
            return;
        }
        var doc = Selected;
        bool changed = doc != _shownDoc;
        _shownDoc = doc;

        if (doc == null)
        {
            SetText("");
            OriginalImage.Source = null;
            RefreshChrome();
            return;
        }

        if (changed)
        {
            doc.ViewPage = 1;
            _zoom = 1;
            OriginalImage.Source = null;
        }

        SetText(doc.State == DocState.Failed ? "" : doc.EditedText ?? TextFormatter.Format(doc.Pages, doc.KnownPages, Fmt));
        RefreshChrome();
        RequestPreview(doc);
        if (!changed && doc.ViewPage > 1)
            Dispatcher.BeginInvoke(() => GoToPage(doc.ViewPage), DispatcherPriority.Loaded);
    }

    /// <summary>Actualiza todo menos el texto (para no mover lo que la persona está leyendo).</summary>
    void RefreshChrome()
    {
        var doc = Selected;
        Title = _combined ? "Todos juntos — Transcriptor" : doc == null ? "Transcriptor" : $"{doc.DisplayName} — Transcriptor";
        EmptyState.Visibility = doc == null && !_combined ? Visibility.Visible : Visibility.Collapsed;
        ActionBar.Visibility = _docs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToggleCombinedButton.Visibility = _docs.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        ToggleCombinedButton.IsChecked = _combined;
        UpdateOriginalTitle();

        bool failed = !_combined && doc?.State == DocState.Failed;
        ErrorState.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        if (doc != null && failed)
        {
            ErrorTitle.Text = $"No se pudo leer «{doc.DisplayName}»";
            ErrorText.Text = doc.ErrorMessage ?? "";
            ErrorDetails.Text = doc.ErrorDetails ?? "";
            ErrorDetails.Visibility = Visibility.Collapsed;
            ErrorDetailsButton.Visibility = string.IsNullOrEmpty(doc.ErrorDetails) ? Visibility.Collapsed : Visibility.Visible;
            ErrorRetryButton.IsEnabled = CanRetry(doc);
        }

        if (_combined)
        {
            UpdateCombinedHeader();
            if (ViewDoc is { } view) UpdatePageNav(view);
            bool nothingYet = !_docs.Any(d => d.HasText) && _docs.Any(d => d.State is DocState.Working or DocState.Waiting);
            WorkingHint.Visibility = nothingYet ? Visibility.Visible : Visibility.Collapsed;
            WorkingText.Text = "Leyendo los documentos…";
            WorkingSub.Text = "Se juntan en el orden de la lista.";
            TextOut.IsReadOnly = true; // las correcciones se hacen en cada documento
            SpellCheck.SetIsEnabled(TextOut, false);
        }
        else if (doc != null)
        {
            UpdateHeader(doc);
            UpdatePageNav(doc);
            UpdateWorkingHint(doc);
            TextOut.IsReadOnly = !doc.IsFinished;
            SpellCheck.SetIsEnabled(TextOut, doc.IsFinished && TextOut.Text.Length < 60_000);
        }
        UpdateActionButtons();
        UpdateFooter();
        RefreshStatusBar();
    }

    void UpdateHeader(DocumentItem doc)
    {
        DocTitle.Text = doc.DisplayName;
        DocTitle.ToolTip = doc.ToolTipText;
        DocSubtitle.Text = doc.PagesLabel.Length > 0 ? $"{doc.TypeLabel} · {doc.PagesLabel}" : doc.TypeLabel;
    }

    void UpdatePageNav(DocumentItem doc)
    {
        int total = Math.Max(1, doc.KnownPages);
        doc.ViewPage = Math.Clamp(doc.ViewPage, 1, total);
        PageNav.Visibility = total > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageLabel.Text = $"Página {doc.ViewPage} de {total}";
        PrevPageButton.IsEnabled = doc.ViewPage > 1;
        NextPageButton.IsEnabled = doc.ViewPage < total;
    }

    void UpdateWorkingHint(DocumentItem doc)
    {
        bool show = doc.State is DocState.Working or DocState.Waiting && doc.Pages.Count == 0;
        WorkingHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (doc.State == DocState.Waiting)
        {
            WorkingText.Text = "En espera";
            WorkingSub.Text = "Se leerá en cuanto termine el documento anterior.";
        }
        else
        {
            WorkingText.Text = doc.KnownPages > 1 ? $"Leyendo página 1 de {doc.KnownPages}…" : "Leyendo el documento…";
            WorkingSub.Text = "Tarda unos segundos por página.";
        }
    }

    void UpdateActionButtons()
    {
        MoreButton.IsEnabled = _docs.Count > 0;
        if (_combined)
        {
            CopyButton.IsEnabled = CombinedCanCopy;
            SaveWordButton.IsEnabled = SaveTxtButton.IsEnabled = CombinedCanSave;
            return;
        }
        var doc = Selected;
        bool hasText = doc != null && doc.HasText && doc.State != DocState.Failed && !string.IsNullOrWhiteSpace(TextOut.Text);
        CopyButton.IsEnabled = hasText;
        SaveWordButton.IsEnabled = SaveTxtButton.IsEnabled = hasText && doc!.IsFinished;
    }

    void UpdateFooter()
    {
        if (_combined)
        {
            UpdateCombinedFooter();
            return;
        }
        var doc = Selected;
        if (doc == null || doc.State == DocState.Failed || !doc.HasText)
        {
            FooterInfo.Text = "";
            return;
        }

        var parts = new List<string>();
        int words = TextFormatter.CountWords(TextOut.Text);
        parts.Add($"{words.ToString("N0", Es)} palabra{(words == 1 ? "" : "s")}");
        if (doc.State == DocState.Working)
            parts.Add($"van {doc.Pages.Count} de {doc.KnownPages} páginas");
        else if (doc.State == DocState.Stopped)
            parts.Add($"se leyeron {doc.Pages.Count} de {doc.KnownPages} páginas");
        parts.Add(doc.UsedOcr ? "leído de imagen: compara nombres, fechas y cantidades con el original" : "texto tomado tal cual del PDF");
        if (doc.EditedText != null) parts.Add("con tus correcciones");
        FooterInfo.Text = Capitalize(string.Join("  ·  ", parts));
        FooterInfo.ToolTip = FooterInfo.Text;
    }

    void SetText(string text)
    {
        _settingText = true;
        TextOut.Text = text;
        TextOut.ScrollToHome();
        TextOut.CaretIndex = 0;
        _settingText = false;
    }

    void AppendText(string text)
    {
        _settingText = true;
        TextOut.AppendText(text);
        _settingText = false;
    }

    void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingText || _combined) return;
        var doc = Selected;
        if (doc == null || !doc.IsFinished) return;
        doc.EditedText = TextOut.Text;
        MarkDirty(doc);
        UpdateFooter();
        UpdateActionButtons();
    }

    void UpdateListChrome()
    {
        EmptyListHint.Visibility = _docs.Count == 0 && _ajustes.ShowList ? Visibility.Visible : Visibility.Collapsed;
        ClearAllButton.Visibility = _docs.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        UpdateCreatePdfButtons();
        ListLabel.Text = _docs.Count == 0 ? "DOCUMENTOS" : $"DOCUMENTOS ({_docs.Count})";
        ActionBar.Visibility = _docs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_docs.Count > 0) EmptyNotice.Visibility = Visibility.Collapsed;
    }

    // =====================================================================
    //  Barra de estado y avisos (no tapan nada: van en la barra de abajo)
    // =====================================================================

    void RefreshStatusBar()
    {
        var doc = Selected;
        bool working = doc?.State == DocState.Working;
        bool canResume = doc?.State == DocState.Stopped && (doc.KnownPages == 0 || doc.Pages.Count < doc.KnownPages);
        StatusProgress.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        StatusProgress.Value = doc?.Progress ?? 0;
        CancelButton.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = working && !doc!.StopRequested;
        ResumeButton.Visibility = canResume ? Visibility.Visible : Visibility.Collapsed;
        if (_noticeActive) return;

        int pending = _docs.Count(d => d != doc && d.State is DocState.Waiting or DocState.Working);
        string queue = pending == 0 ? "" : pending == 1 ? "  ·  1 documento más por leer" : $"  ·  {pending} documentos más por leer";

        if (doc == null)
        {
            SetStatus("", Res("MutedBrush"), "Elige un documento de la lista." + queue);
            return;
        }
        switch (doc.State)
        {
            case DocState.Waiting:
                SetStatus("", Res("MutedBrush"), "En espera: se leerá en cuanto termine el documento anterior.");
                break;
            case DocState.Working:
                SetStatus("", Res("AccentBrush"), (doc.StopRequested ? "Deteniendo al terminar esta página…" : doc.StatusText) + queue);
                break;
            case DocState.Done:
                SetStatus("", Res("OkBrush"), (doc.UsedOcr ? "Listo. Compara con el original y corrige lo que haga falta." : "Listo.") + queue);
                break;
            case DocState.Stopped:
                SetStatus("", Res("WarnBrush"), (doc.Pages.Count == 0
                    ? "Lectura detenida antes de empezar."
                    : $"Lectura detenida: se leyeron {doc.Pages.Count} de {doc.KnownPages} páginas.") + queue);
                break;
            default:
                SetStatus("", Res("ErrBrush"), "No se pudo leer este archivo." + queue);
                break;
        }
    }

    void SetStatus(string glyph, Brush brush, string text)
    {
        StatusIcon.Text = glyph;
        StatusIcon.Foreground = brush;
        if (StatusText.Text == text) return;
        StatusText.Text = text;
        var peer = UIElementAutomationPeer.FromElement(StatusText) ?? UIElementAutomationPeer.CreatePeerForElement(StatusText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    void ShowNotice(string text, NoticeKind kind = NoticeKind.Success)
    {
        if (_docs.Count == 0)
        {
            EmptyNotice.Text = text;
            EmptyNotice.Foreground = Res(kind is NoticeKind.Error or NoticeKind.Warning ? "ErrBrush" : "MutedBrush");
            EmptyNotice.Visibility = Visibility.Visible;
        }
        else
        {
            _noticeActive = true;
            var (glyph, brush) = kind switch
            {
                NoticeKind.Success => ("", "OkBrush"),
                NoticeKind.Info => ("", "AccentBrush"),
                NoticeKind.Warning => ("", "WarnBrush"),
                _ => ("", "ErrBrush"),
            };
            SetStatus(glyph, Res(brush), text);
        }
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(kind is NoticeKind.Error or NoticeKind.Warning ? 7 : 4);
        _noticeTimer.Start();
    }

    void EndNotice()
    {
        _noticeTimer.Stop();
        _noticeActive = false;
        EmptyNotice.Visibility = Visibility.Collapsed;
        RefreshStatusBar();
    }

    // =====================================================================
    //  Original: vista previa, páginas, zoom y sincronía con el texto
    // =====================================================================

    async void RequestPreview(DocumentItem doc)
    {
        int request = ++_previewRequest;
        OriginalPasswordButton.Visibility = Visibility.Collapsed;
        if (doc.State == DocState.Failed || !_ajustes.ShowOriginal)
        {
            if (doc.State == DocState.Failed) OriginalImage.Source = null;
            OriginalHint.Visibility = Visibility.Collapsed;
            return;
        }

        int page = Math.Clamp(doc.ViewPage, 1, Math.Max(1, doc.KnownPages));
        int rotation = doc.Pages.FirstOrDefault(p => p.Number == page)?.RotationDegrees ?? 0;
        var cached = _previewCache.FirstOrDefault(c => c.Doc == doc && c.Page == page && c.Rotation == rotation);
        if (cached.Image != null)
        {
            ApplyPreview(cached.Image);
            return;
        }

        OriginalHint.Text = "Cargando la página…";
        OriginalHint.Visibility = OriginalImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            var source = doc.Source;
            string? password = doc.Password;
            var task = Task.Run(() => PreviewService.RenderAsync(source, page, rotation, password));
            _previewTask = task;
            var image = await task;
            if (request != _previewRequest) return;
            _previewCache.AddFirst((doc, page, rotation, image));
            while (_previewCache.Count > PreviewCacheSize) _previewCache.RemoveLast();
            ApplyPreview(image);
        }
        catch (Exception ex)
        {
            if (request != _previewRequest) return;
            OriginalImage.Source = null;
            bool reading = doc.State is DocState.Working or DocState.Waiting;
            if (doc.Source.FilePath != null && !File.Exists(doc.Source.FilePath))
            {
                OriginalHint.Text = "No se encontró el archivo original (¿se movió o se borró?).\nEl texto que ya se leyó sigue aquí.";
            }
            else if (doc.Source.IsPdf && PdfReader.IsPasswordError(ex) && !reading)
            {
                // Al abrir el programa otro día la contraseña ya no está (nunca se guarda).
                bool wrong = doc.Password != null;
                doc.Password = null;
                OriginalHint.Text = wrong
                    ? "La contraseña no fue correcta. Intenta de nuevo."
                    : "Este PDF tiene contraseña. Escríbela para ver la página original.";
                OriginalPasswordButton.Visibility = Visibility.Visible;
            }
            else
            {
                OriginalHint.Text = doc.Source.IsPdf && doc.Password == null && reading
                    ? "La página aparecerá aquí en cuanto se abra el documento."
                    : "No se pudo mostrar la página original.";
            }
            OriginalHint.Visibility = Visibility.Visible;
        }
    }

    void OnOriginalPasswordClick(object sender, RoutedEventArgs e)
    {
        var doc = ViewDoc;
        if (doc == null) return;
        string? password = PasswordPrompt.Ask(this, doc.DisplayName, wrongBefore: false);
        if (password == null) return;
        doc.Password = password;
        RequestPreview(doc);
    }

    void ApplyPreview(BitmapSource image)
    {
        OriginalImage.Source = image;
        OriginalHint.Visibility = Visibility.Collapsed;
        ApplyZoom();
    }

    void InvalidatePreview(DocumentItem doc)
    {
        var node = _previewCache.First;
        while (node != null)
        {
            var next = node.Next;
            if (node.Value.Doc == doc) _previewCache.Remove(node);
            node = next;
        }
    }

    void ApplyZoom()
    {
        if (OriginalImage.Source is not BitmapSource bmp || bmp.PixelWidth == 0) return;
        double available = Math.Max(120, OriginalScroller.ActualWidth - 32 - 14);
        double width = available * _zoom;
        OriginalImage.Width = width;
        OriginalImage.Height = width * bmp.PixelHeight / bmp.PixelWidth;
    }

    void SetZoom(double zoom, Point? anchor = null)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var sv = OriginalScroller;
        double ax = anchor?.X ?? sv.ViewportWidth / 2, ay = anchor?.Y ?? sv.ViewportHeight / 2;
        double rx = (sv.HorizontalOffset + ax) / Math.Max(1, sv.ExtentWidth);
        double ry = (sv.VerticalOffset + ay) / Math.Max(1, sv.ExtentHeight);
        _zoom = zoom;
        ApplyZoom();
        sv.UpdateLayout();
        sv.ScrollToHorizontalOffset(rx * sv.ExtentWidth - ax);
        sv.ScrollToVerticalOffset(ry * sv.ExtentHeight - ay);
    }

    void OnZoomInClick(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);
    void OnZoomOutClick(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);
    void OnZoomFitClick(object sender, RoutedEventArgs e) => SetZoom(1);
    void OnOriginalSizeChanged(object sender, SizeChangedEventArgs e) => ApplyZoom();

    void OnOriginalWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        SetZoom(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), e.GetPosition(OriginalScroller));
        e.Handled = true;
    }

    void OnOriginalMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInside<ScrollBar>(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2)
        {
            SetZoom(1);
            e.Handled = true;
            return;
        }
        var sv = OriginalScroller;
        if (sv.ExtentWidth <= sv.ViewportWidth + 1 && sv.ExtentHeight <= sv.ViewportHeight + 1) return;
        _panStart = e.GetPosition(sv);
        _panH = sv.HorizontalOffset;
        _panV = sv.VerticalOffset;
        sv.CaptureMouse();
        sv.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    void OnOriginalMouseMove(object sender, MouseEventArgs e)
    {
        if (_panStart is not Point start) return;
        var p = e.GetPosition(OriginalScroller);
        OriginalScroller.ScrollToHorizontalOffset(_panH - (p.X - start.X));
        OriginalScroller.ScrollToVerticalOffset(_panV - (p.Y - start.Y));
    }

    void OnOriginalMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_panStart == null) return;
        _panStart = null;
        OriginalScroller.ReleaseMouseCapture();
        OriginalScroller.Cursor = null;
    }

    static bool IsInside<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    void OnPrevPageClick(object sender, RoutedEventArgs e) => GoToPage((ViewDoc?.ViewPage ?? 1) - 1);
    void OnNextPageClick(object sender, RoutedEventArgs e) => GoToPage((ViewDoc?.ViewPage ?? 1) + 1);

    /// <summary>Muestra una página del original y lleva el texto al comienzo de esa página.</summary>
    void GoToPage(int page)
    {
        var doc = ViewDoc;
        if (doc == null) return;
        page = Math.Clamp(page, 1, Math.Max(1, doc.KnownPages));
        bool changed = page != doc.ViewPage;
        doc.ViewPage = page;
        UpdatePageNav(doc);
        if (changed) RequestPreview(doc);

        if (TextIndexOf(doc, page) is int index) ScrollTextTo(index); // si no, esa página todavía no se ha leído
    }

    void OnTextScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 || _syncFromOriginal) return;
        _syncTimer.Stop();
        _syncTimer.Start();
    }

    /// <summary>Cuando se recorre el texto, el original cambia a la página que se está leyendo.</summary>
    void SyncOriginalToText()
    {
        if (_syncFromOriginal) return;
        int line = TextOut.GetFirstVisibleLineIndex();
        if (line < 0) return;
        int probe = Math.Min(line + 2, Math.Max(0, TextOut.LineCount - 1));
        int index = TextOut.GetCharacterIndexFromLineIndex(probe);
        if (index < 0) return;

        if (_combined)
        {
            // En «Todos juntos» el original y la lista siguen al documento que se está leyendo.
            var (current, currentPage) = LocateInCombined(index);
            if (current == null) return;
            bool docChanged = current != _combinedDoc;
            if (!docChanged && currentPage == current.ViewPage) return;
            _combinedDoc = current;
            current.ViewPage = currentPage;
            if (docChanged)
            {
                _syncingSelection = true;
                DocList.SelectedItem = current;
                _syncingSelection = false;
                DocList.ScrollIntoView(current);
                UpdateOriginalTitle();
                RefreshStatusBar();
            }
            UpdatePageNav(current);
            RequestPreview(current);
            return;
        }

        var doc = Selected;
        if (doc == null || doc.KnownPages <= 1) return;

        int page = 1;
        foreach (var m in TextFormatter.FindPageMarkers(TextOut.Text))
        {
            if (m.Index <= index) page = m.Page;
            else break;
        }
        if (page == doc.ViewPage) return;
        doc.ViewPage = page;
        UpdatePageNav(doc);
        RequestPreview(doc);
    }

    // =====================================================================
    //  Paneles: lista y original
    // =====================================================================

    /// <summary>Ancho de la barra lateral contraída (solo íconos).</summary>
    const double RailWidth = 60;
    const string GlyphCollapse = "", GlyphExpand = "";

    void OnToggleListClick(object sender, RoutedEventArgs e)
    {
        _ajustes.ShowList = !_ajustes.ShowList;
        _ajustes.Save();
        ApplySidebarMode();
    }

    /// <summary>
    /// Barra lateral completa (botones con texto y lista con nombres) o contraída a una franja de íconos
    /// para dejarle más espacio al texto. Lo elegido se recuerda.
    /// </summary>
    void ApplySidebarMode()
    {
        bool full = _ajustes.ShowList;
        var textVisibility = full ? Visibility.Visible : Visibility.Collapsed;
        AppName.Visibility = AddLabel.Visibility = PasteText.Visibility = CreatePdfText.Visibility = textVisibility;
        LanguageText.Visibility = LanguageChevron.Visibility = textVisibility;
        ListHeader.Visibility = textVisibility;
        RailSeparator.Visibility = full ? Visibility.Collapsed : Visibility.Visible;

        foreach (var button in new Button[] { AddButton, PasteButton, CreatePdfButton, LanguageButton })
        {
            if (full) button.ClearValue(PaddingProperty);
            else button.Padding = new Thickness(0);
        }
        AddButton.HorizontalContentAlignment = PasteButton.HorizontalContentAlignment = CreatePdfButton.HorizontalContentAlignment =
            full ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        LanguageButton.HorizontalContentAlignment = full ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        DockPanel.SetDock(HelpButton, full ? Dock.Right : Dock.Bottom);
        HelpButton.Margin = full ? new Thickness(4, 0, 0, 0) : new Thickness(0, 4, 0, 0);

        DocList.ItemTemplate = (DataTemplate)FindResource(full ? "DocFullTemplate" : "DocCompactTemplate");
        DocList.ItemContainerStyle = (Style)FindResource(full ? "DocItem" : "DocItemCompact");

        string toggle = full ? "Contraer la barra lateral" : "Expandir la barra lateral";
        ToggleListButton.Content = full ? GlyphCollapse : GlyphExpand;
        ToggleListButton.ToolTip = toggle;
        AutomationProperties.SetName(ToggleListButton, toggle);
        AddButton.ToolTip = full ? "Elegir fotos o PDFs (Ctrl+O)" : "Añadir archivos (Ctrl+O)";
        PasteButton.ToolTip = full
            ? "Pega una imagen que copiaste o una captura de pantalla (Windows + Shift + S)"
            : "Pegar imagen copiada (Ctrl+V)";
        CreatePdfButton.ToolTip = full
            ? "Junta las fotos y PDFs de la lista en un solo PDF, en el orden que elijas"
            : "Crear un PDF con los documentos de la lista";

        SetListWidth(full ? ListWidthFor(Root.ActualWidth) : RailWidth);
        UpdateListChrome();
    }

    static double ListWidthFor(double width) => width >= 1280 || width == 0 ? 260 : width >= 1100 ? 236 : 214;

    void SetListWidth(double width)
    {
        ListColumn.Width = new GridLength(width);
        // En pantallas angostas no caben los atajos junto al texto de los botones.
        var shortcuts = _ajustes.ShowList && width >= 240 ? Visibility.Visible : Visibility.Collapsed;
        AddShortcut.Visibility = PasteShortcut.Visibility = shortcuts;
    }

    void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_ajustes.ShowList) SetListWidth(ListWidthFor(e.NewSize.Width));
    }

    void OnToggleOriginalClick(object sender, RoutedEventArgs e) => SetShowOriginal(ToggleOriginalButton.IsChecked == true);
    void OnShowOriginalMenuToggled(object sender, RoutedEventArgs e) => SetShowOriginal(MenuShowOriginal.IsChecked);

    void SetShowOriginal(bool show)
    {
        _ajustes.ShowOriginal = show;
        _ajustes.Save();
        ApplyOriginalVisibility();
        if (show && ViewDoc is { } doc) RequestPreview(doc);
    }

    void ApplyOriginalVisibility()
    {
        bool show = _ajustes.ShowOriginal;
        if (!show && OriginalColumn.Width.Value > 0) _originalWidth = OriginalColumn.Width;
        OriginalColumn.Width = show ? _originalWidth : new GridLength(0);
        OriginalColumn.MinWidth = show ? 240 : 0;
        OriginalPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Splitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToggleOriginalButton.IsChecked = show;
    }

    // =====================================================================
    //  Botones y menú
    // =====================================================================

    void OnOpenClick(object sender, RoutedEventArgs e)
    {
        string images = string.Join(";", DocumentProcessor.ImageExtensions.Select(x => "*" + x));
        var dlg = new OpenFileDialog
        {
            Title = "Elige fotos o PDFs para leer",
            Multiselect = true,
            Filter = $"Fotos y PDF|*.pdf;{images}|Solo PDF|*.pdf|Solo fotos|{images}|Todos los archivos|*.*",
        };
        if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
    }

    void OnPasteClick(object sender, RoutedEventArgs e)
    {
        if (!TryPaste())
            ShowNotice("No hay ninguna imagen copiada. Copia una imagen o haz una captura con Windows + Shift + S.", NoticeKind.Warning);
    }

    bool TryPaste()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                if (files.Count > 0)
                {
                    AddFiles(files);
                    return true;
                }
            }
            var png = GetClipboardImagePng();
            if (png != null)
            {
                AddPastedImage(png);
                return true;
            }
        }
        catch { /* el portapapeles a veces está ocupado por otro programa */ }
        return false;
    }

    static byte[]? GetClipboardImagePng()
    {
        var data = Clipboard.GetDataObject();
        if (data == null) return null;
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream pngStream)
            return pngStream.ToArray();
        if (!Clipboard.ContainsImage()) return null;

        var source = Clipboard.GetImage();
        if (source == null) return null;
        // La transparencia que llega del portapapeles suele venir mal; se quita.
        var opaque = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(opaque));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    string ExportText(DocumentItem doc, string? currentText = null) =>
        TextFormatter.ForExport(currentText ?? doc.EditedText ?? TextFormatter.Format(doc.Pages, doc.KnownPages, Fmt),
            _ajustes.IncludePageMarkers);

    void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!CopyButton.IsEnabled) return;
        var doc = Selected;
        if (!_combined && doc == null) return;
        string text = _combined ? TextFormatter.ForExport(TextOut.Text, _ajustes.IncludePageMarkers) : ExportText(doc!, TextOut.Text);
        bool copied = false;
        for (int i = 0; i < 5 && !copied; i++)
        {
            try { Clipboard.SetText(text); copied = true; }
            catch { Thread.Sleep(80); }
        }
        if (!copied)
        {
            ShowNotice("No se pudo copiar. Intenta otra vez.", NoticeKind.Error);
            return;
        }

        if (_combined)
        {
            int incomplete = _docs.Count(d => d.State != DocState.Done);
            ShowNotice(incomplete == 0
                ? $"Se copiaron los {_docs.Count} documentos juntos, en el orden de la lista. Ya puedes pegarlo con Ctrl+V."
                : $"Se copió lo ya leído de los documentos ({incomplete} sin terminar o sin leer).", incomplete == 0 ? NoticeKind.Success : NoticeKind.Info);
            return;
        }

        int missing = doc!.KnownPages - doc.Pages.Count;
        if (missing > 0)
        {
            string ready = doc.Pages.Count == 1 ? "la página ya leída" : $"las {doc.Pages.Count} páginas ya leídas";
            ShowNotice($"Se copió {ready} (faltan {missing}).", NoticeKind.Info);
        }
        else
        {
            ShowNotice("Texto copiado. Ya puedes pegarlo con Ctrl+V donde quieras.");
        }
    }

    void OnSaveWordClick(object sender, RoutedEventArgs e) =>
        SaveAs("Documento de Word (*.docx)|*.docx", ".docx", (path, text) => DocxWriter.Save(path, text));

    void OnSaveTxtClick(object sender, RoutedEventArgs e) =>
        SaveAs("Texto (*.txt)|*.txt", ".txt", (path, text) => File.WriteAllText(path, text, new UTF8Encoding(true)));

    void SaveAs(string filter, string extension, Action<string, string> write)
    {
        if (!SaveWordButton.IsEnabled) return;
        var doc = _combined ? _docs.FirstOrDefault(d => d.Source.FilePath != null) ?? _docs.FirstOrDefault() : Selected;
        if (doc == null) return;
        var dlg = new SaveFileDialog
        {
            Title = _combined ? "Guardar todos los documentos juntos" : "Guardar texto",
            Filter = filter,
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = (_combined ? "Documentos juntos" : SafeName(Path.GetFileNameWithoutExtension(doc.DisplayName))) + extension,
            InitialDirectory = DefaultFolder(doc),
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            write(dlg.FileName, _combined ? TextFormatter.ForExport(TextOut.Text, _ajustes.IncludePageMarkers) : ExportText(doc, TextOut.Text));
            ShowNotice($"Guardado: {Path.GetFileName(dlg.FileName)} (en «{FolderLabel(dlg.FileName)}»).");
        }
        catch (IOException)
        {
            ShowNotice("No se pudo guardar. Si ese archivo está abierto en Word, ciérralo e intenta de nuevo.", NoticeKind.Error);
        }
        catch (UnauthorizedAccessException)
        {
            ShowNotice("No hay permiso para guardar en esa carpeta. Elige otra, por ejemplo «Documentos».", NoticeKind.Error);
        }
    }

    void OnSaveAllWordClick(object sender, RoutedEventArgs e) => SaveAll(".docx", (p, t) => DocxWriter.Save(p, t));
    void OnSaveAllTxtClick(object sender, RoutedEventArgs e) => SaveAll(".txt", (p, t) => File.WriteAllText(p, t, new UTF8Encoding(true)));

    void SaveAll(string extension, Action<string, string> write)
    {
        var ready = _docs.Where(d => d.IsFinished && d.HasText).ToList();
        if (ready.Count == 0)
        {
            ShowNotice("Todavía no hay documentos leídos para guardar.", NoticeKind.Warning);
            return;
        }
        var dlg = new OpenFolderDialog
        {
            Title = ready.Count == 1 ? "Elige dónde guardar el documento" : $"Elige la carpeta donde guardar los {ready.Count} documentos",
            InitialDirectory = DefaultFolder(ready[0]),
        };
        if (dlg.ShowDialog(this) != true) return;

        int saved = 0;
        var failed = new List<string>();
        foreach (var d in ready)
        {
            try
            {
                string path = UniquePath(Path.Combine(dlg.FolderName, SafeName(Path.GetFileNameWithoutExtension(d.DisplayName)) + extension));
                write(path, ExportText(d));
                saved++;
            }
            catch { failed.Add(d.DisplayName); }
        }
        string folder = Path.GetFileName(dlg.FolderName.TrimEnd('\\')) is { Length: > 0 } f ? f : dlg.FolderName;
        if (failed.Count == 0)
            ShowNotice(saved == 1 ? $"Se guardó 1 documento en «{folder}»." : $"Se guardaron {saved} documentos en «{folder}».");
        else
            ShowNotice($"Se guardaron {saved}. No se pudieron guardar: {string.Join(", ", failed)}.", NoticeKind.Warning);
    }

    static string DefaultFolder(DocumentItem doc) =>
        doc.Source.FilePath != null && Path.GetDirectoryName(doc.Source.FilePath) is { } dir
            ? dir
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    static string FolderLabel(string file) => Path.GetFileName(Path.GetDirectoryName(file)) ?? "";

    static string SafeName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length == 0 ? "documento" : name;
    }

    static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    static bool CanRetry(DocumentItem doc) =>
        doc.State is not (DocState.Working or DocState.Waiting)
        && (doc.Source.Bytes != null || DocumentProcessor.IsSupported(doc.Source.FilePath!));

    void OnRetryClick(object sender, RoutedEventArgs e)
    {
        var doc = Selected;
        if (doc == null || !CanRetry(doc)) return;
        if (doc.EditedText != null && !Confirm("Al volver a leerlo se perderán las correcciones que hiciste a mano.\n\n¿Continuar?"))
            return;
        doc.Reset();
        InvalidatePreview(doc);
        MarkDirty(doc);
        _shownDoc = null;
        ShowSelected();
        StartQueue();
    }

    void OnCancelClick(object sender, RoutedEventArgs e)
    {
        var doc = _docs.FirstOrDefault(d => d.State == DocState.Working);
        if (doc == null) return;
        doc.StopRequested = true;
        doc.Cts?.Cancel();
        RefreshStatusBar();
    }

    void OnResumeClick(object sender, RoutedEventArgs e)
    {
        var doc = Selected;
        if (doc?.State != DocState.Stopped) return;
        doc.State = DocState.Waiting;
        doc.RefreshStatus();
        RefreshChrome();
        StartQueue();
    }

    void OnStopAllClick(object sender, RoutedEventArgs e)
    {
        foreach (var d in _docs.Where(d => d.State == DocState.Waiting).ToList())
        {
            d.State = DocState.Stopped;
            d.RefreshStatus();
            MarkDirty(d);
        }
        OnCancelClick(sender, e);
        RefreshChrome();
    }

    void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (Selected is { } doc) RemoveDocument(doc);
    }

    void OnRemoveItemClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DocumentItem doc) RemoveDocument(doc);
        e.Handled = true;
    }

    void RemoveDocument(DocumentItem doc)
    {
        if (doc.EditedText != null && !Confirm($"Hiciste correcciones a «{doc.DisplayName}». Si no lo guardaste en Word, se perderán.\n\n¿Quitarlo de la lista?"))
            return;
        int index = _docs.IndexOf(doc);
        doc.Cts?.Cancel();
        _docs.Remove(doc);
        _dirty.Remove(doc);
        Sesion.DeleteDoc(doc);
        InvalidatePreview(doc);
        if (_combinedDoc == doc) _combinedDoc = null;
        if (_docs.Count > 0) DocList.SelectedIndex = Math.Min(index, _docs.Count - 1);
        ShowSelected();
    }

    /// <summary>«Borrar todo»: vacía la lista y borra el texto guardado en esta computadora.</summary>
    void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (_docs.Count == 0) return;
        string count = _docs.Count == 1 ? "el documento" : $"los {_docs.Count} documentos";
        string question = $"Se quitarán {count} de la lista y se borrará el texto guardado en esta computadora.\n\n" +
                          (_docs.Any(d => d.EditedText != null) ? "Las correcciones que no guardaste en Word se perderán. " : "") +
                          "Tus archivos originales (fotos y PDF) no se tocan.\n\n¿Borrar todo?";
        if (!Confirm(question, "Borrar todo")) return;
        ClearAll();
    }

    void ClearAll()
    {
        foreach (var d in _docs) d.Cts?.Cancel();
        _docs.Clear();
        _dirty.Clear();
        _saveTimer.Stop();
        _listDirty = false;
        _previewCache.Clear();
        _pasteCount = 0;
        bool deleted = Sesion.DeleteAll();
        ShowSelected();
        if (deleted) ShowNotice("Listo: se borró la lista y el texto guardado.");
        else ShowNotice("Se vació la lista, pero no se pudo borrar todo lo guardado. Cierra el programa y vuelve a intentarlo.", NoticeKind.Warning);
    }

    void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (Selected?.Source.FilePath is not { } path || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch { ShowNotice("No se pudo abrir la carpeta.", NoticeKind.Error); }
    }

    void OnMoreClick(object sender, RoutedEventArgs e)
    {
        MoreMenu.PlacementTarget = MoreButton;
        MoreMenu.Placement = PlacementMode.Top;
        MoreMenu.IsOpen = true;
    }

    void OnMoreMenuOpened(object sender, RoutedEventArgs e)
    {
        var doc = Selected;
        MenuRetry.IsEnabled = doc != null && CanRetry(doc);
        MenuSaveAllWord.IsEnabled = MenuSaveAllTxt.IsEnabled = _docs.Any(d => d.IsFinished && d.HasText);
        MenuPageMarkers.IsChecked = _ajustes.IncludePageMarkers;
        MenuFixes.IsChecked = _ajustes.ApplyFixes;
        MenuShowOriginal.IsChecked = _ajustes.ShowOriginal;
        MenuOpenFolder.IsEnabled = doc?.Source.FilePath != null;
        MenuStopAll.IsEnabled = _docs.Any(d => d.State is DocState.Working or DocState.Waiting);
        MenuRemove.IsEnabled = doc != null;
        MenuClear.IsEnabled = _docs.Count > 0;
    }

    void OnPageMarkersToggled(object sender, RoutedEventArgs e)
    {
        _ajustes.IncludePageMarkers = MenuPageMarkers.IsChecked;
        _ajustes.Save();
        ShowNotice(_ajustes.IncludePageMarkers
            ? "Al copiar y guardar se incluirán los números de página."
            : "Al copiar y guardar ya no se incluirán los números de página.", NoticeKind.Info);
    }

    void OnFixesToggled(object sender, RoutedEventArgs e)
    {
        bool apply = MenuFixes.IsChecked;
        if (!ConfirmReformat())
        {
            MenuFixes.IsChecked = _ajustes.ApplyFixes;
            return;
        }
        _ajustes.ApplyFixes = apply;
        _ajustes.Save();
        _shownDoc = null;
        ShowSelected();
        ShowNotice(apply ? "Correcciones automáticas activadas." : "Se muestra el texto tal como lo leyó el OCR, sin correcciones.", NoticeKind.Info);
    }

    void OnFormatChanged(object sender, RoutedEventArgs e)
    {
        if (_ignoreFormatChange || !IsLoaded) return;
        bool reflow = Reflow;
        if (reflow == _ajustes.Reflow) return;
        if (!ConfirmReformat())
        {
            _ignoreFormatChange = true;
            (_ajustes.Reflow ? ParagraphMode : LinesMode).IsChecked = true;
            _ignoreFormatChange = false;
            return;
        }
        _ajustes.Reflow = reflow;
        _ajustes.Save();
        ApplyTextWrapping();
        ShowSelected();
    }

    /// <summary>Rearmar el texto borra las correcciones a mano: se pregunta antes.</summary>
    bool ConfirmReformat()
    {
        var edited = _docs.Where(d => d.EditedText != null).ToList();
        if (edited.Count == 0) return true;
        if (!Confirm("Este cambio vuelve a acomodar el texto y se perderán las correcciones que hiciste a mano.\n\n¿Continuar?"))
            return false;
        foreach (var d in edited)
        {
            d.EditedText = null;
            MarkDirty(d);
        }
        return true;
    }

    /// <summary>En «Saltos de línea» cada renglón se respeta sin partirlo (antes quedaban palabras sueltas).</summary>
    void ApplyTextWrapping()
    {
        bool reflow = ParagraphMode.IsChecked == true;
        TextOut.TextWrapping = reflow ? TextWrapping.Wrap : TextWrapping.NoWrap;
        TextOut.HorizontalScrollBarVisibility = reflow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
    }

    void OnErrorDetailsClick(object sender, RoutedEventArgs e) =>
        ErrorDetails.Visibility = ErrorDetails.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    void OnHelpClick(object sender, RoutedEventArgs e) => Dialogos.ShowHelp(this);

    bool Confirm(string message, string title = "Transcriptor") =>
        MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    // ----- Tamaño de letra -----

    void OnFontSmaller(object sender, RoutedEventArgs e) => SetFont(TextOut.FontSize - 2);
    void OnFontBigger(object sender, RoutedEventArgs e) => SetFont(TextOut.FontSize + 2);

    void SetFont(double size, bool save = true)
    {
        size = Math.Clamp(Math.Round(size), MinFont, MaxFont);
        TextOut.FontSize = size;
        FontSmaller.IsEnabled = size > MinFont;
        FontBigger.IsEnabled = size < MaxFont;
        if (!save) return;
        _ajustes.FontSize = size;
        _ajustes.Save();
    }

    void OnTextMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        SetFont(TextOut.FontSize + (e.Delta > 0 ? 2 : -2));
        e.Handled = true;
    }

    // ----- Teclado -----

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool ctrl = mods == ModifierKeys.Control;
        if (ctrl && e.Key == Key.O) { OnOpenClick(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.S) { OnSaveWordClick(this, e); e.Handled = true; }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C) { OnCopyClick(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.V)
        {
            bool hasImageOrFiles = false;
            try { hasImageOrFiles = Clipboard.ContainsImage() || Clipboard.ContainsFileDropList(); } catch { }
            if (hasImageOrFiles) { TryPaste(); e.Handled = true; }
        }
        else if (ctrl && e.Key is Key.OemPlus or Key.Add) { SetFont(TextOut.FontSize + 2); e.Handled = true; }
        else if (ctrl && e.Key is Key.OemMinus or Key.Subtract) { SetFont(TextOut.FontSize - 2); e.Handled = true; }
        else if (ctrl && e.Key == Key.B) { OnToggleListClick(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.PageDown) { GoToPage((ViewDoc?.ViewPage ?? 1) + 1); e.Handled = true; }
        else if (ctrl && e.Key == Key.PageUp) { GoToPage((ViewDoc?.ViewPage ?? 1) - 1); e.Handled = true; }
        else if (ctrl && e.Key == Key.J) { SetCombined(!_combined); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && e.Key == Key.System && (e.SystemKey is Key.Up or Key.Down) && Selected != null)
        {
            MoveSelected(e.SystemKey == Key.Up ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && DocList.IsKeyboardFocusWithin) { OnRemoveClick(this, e); e.Handled = true; }
    }

    // ----- Arrastrar y soltar -----

    void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DocDragFormat))
        {
            e.Effects = DragDropEffects.None; // reordenar: solo se puede soltar sobre la lista
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            var all = ExpandPaths(files).ToList();
            int ok = all.Count(DocumentProcessor.IsSupported), bad = all.Count - ok;
            _dropAllowed = ok > 0;
            DropTitle.Text = ok switch
            {
                0 => "Estos archivos no son fotos ni PDF",
                1 => "Suelta para leer 1 archivo",
                _ => $"Suelta para leer {ok} archivos",
            };
            DropDetail.Text = bad == 0 || ok == 0 ? "" : bad == 1
                ? "1 archivo no es foto ni PDF y se omitirá."
                : $"{bad} archivos no son fotos ni PDF y se omitirán.";
            DropDetail.Visibility = DropDetail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            DropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            _dropAllowed = false;
        }
        e.Effects = _dropAllowed ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DocDragFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = _dropAllowed && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnOverlayDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DocDragFormat)) return; // lo atiende la lista
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            Activate();
            AddFiles(files);
        }
        e.Handled = true;
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        foreach (var d in _docs) d.Cts?.Cancel();
        SaveSession();
    }

    // =====================================================================
    //  Guardado automático (solo en esta computadora; «Borrar todo» lo elimina)
    // =====================================================================

    void RestoreSession()
    {
        var (docs, selectedId) = Sesion.Load();
        if (docs.Count == 0) return;
        foreach (var d in docs) _docs.Add(d);
        _pasteCount = docs.Select(d => d.Source.Bytes != null && d.DisplayName.StartsWith("Imagen pegada ")
                && int.TryParse(d.DisplayName["Imagen pegada ".Length..], out int n) ? n : 0).Max();
        DocList.SelectedItem = docs.FirstOrDefault(d => d.Id == selectedId) ?? docs[^1];
        DocList.ScrollIntoView(DocList.SelectedItem);
        _saveTimer.Stop();
        _listDirty = false;

        string what = docs.Count == 1 ? "Se abrió el documento de la vez pasada." : $"Se abrieron los {docs.Count} documentos de la vez pasada.";
        Loaded += (_, _) => ShowNotice(what + " Para borrarlos: Más › Borrar todo.", NoticeKind.Info);
    }

    void MarkDirty(DocumentItem doc)
    {
        if (!Sesion.Enabled) return;
        _dirty.Add(doc);
        if (!_saveTimer.IsEnabled) _saveTimer.Start(); // guarda poco después del primer cambio, sin esperar a que se deje de escribir
    }

    void MarkListDirty()
    {
        if (!Sesion.Enabled) return;
        _listDirty = true;
        if (!_saveTimer.IsEnabled) _saveTimer.Start();
    }

    void SaveSession()
    {
        _saveTimer.Stop();
        if (!Sesion.Enabled) return;
        bool ok = true;
        foreach (var d in _dirty.ToList())
        {
            if (_docs.Contains(d))
            {
                try { Sesion.SaveDoc(d); }
                catch { ok = false; continue; }
            }
            _dirty.Remove(d);
        }
        if (_listDirty)
        {
            try { Sesion.SaveList(_docs, Selected); _listDirty = false; }
            catch { ok = false; }
        }
        if (!ok && !_saveFailed && IsVisible)
            ShowNotice("No se pudo guardar el avance en esta computadora (¿disco lleno?). Guarda en Word lo importante.", NoticeKind.Warning);
        _saveFailed = !ok;
    }

    /// <summary>Al apagar o cerrar sesión en Windows con el programa abierto.</summary>
    public void FlushSession() => SaveSession();

    /// <summary>Se intentó abrir el programa otra vez (p. ej. doble clic en un PDF): se usa esta ventana.</summary>
    public void ReceiveFromOtherInstance(string[] files)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;  // asegura que la ventana quede al frente
        Topmost = false;
        if (files.Length > 0) AddFiles(files);
    }

    // =====================================================================
    //  Apoyo para pruebas automáticas (capturas de la ventana)
    // =====================================================================

    public void SetCaptureSize(double width, double height)
    {
        WindowState = WindowState.Normal;
        Width = width;
        Height = height;
    }

    public Task WaitUntilIdleAsync()
    {
        if (!_processing && !_docs.Any(d => d.State == DocState.Waiting)) return Task.CompletedTask;
        _idle = new TaskCompletionSource();
        return _idle.Task;
    }

    public async Task WaitForPreviewAsync()
    {
        try { await _previewTask; } catch { }
        await Task.Delay(150);
    }

    public void SelectIndex(int index)
    {
        if (index >= 0 && index < _docs.Count) DocList.SelectedIndex = index;
    }

    public async Task WaitForFirstPageAsync()
    {
        for (int i = 0; i < 400; i++)
        {
            if (Selected is { State: DocState.Working, Pages.Count: > 0 }) return;
            await Task.Delay(10);
        }
    }

    public void GoToPageForCapture(int page) => GoToPage(page);
    public void StopForCapture() => OnCancelClick(this, new RoutedEventArgs());
    public void ResumeForCapture() => OnResumeClick(this, new RoutedEventArgs());
    public string TextForCapture() => TextOut.Text;
    public void ShowLinesModeForCapture() => LinesMode.IsChecked = true;
    public void ShowToastForCapture(string text) => ShowNotice(text);
    public void ClearAllForCapture() => ClearAll();
    public void CombineForCapture() => SetCombined(true);
    public string DocOrderForCapture() => string.Join(", ", _docs.Select(d => d.PositionLabel + d.DisplayName));

    /// <summary>«2:0,1:2» mueve el documento del lugar 2 al 0 y luego el del 1 al 2 (contando desde 0).</summary>
    public void MoveForCapture(string moves)
    {
        foreach (var move in moves.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = move.Split(':');
            int from = int.Parse(parts[0]), to = int.Parse(parts[1]);
            if (from >= 0 && from < _docs.Count) MoveDocument(_docs[from], to);
        }
    }
    public void PasteFileForCapture(string path) => AddPastedImage(File.ReadAllBytes(path));

    /// <summary>Simula una corrección a mano al final del texto.</summary>
    public void EditForCapture(string text)
    {
        TextOut.CaretIndex = TextOut.Text.Length;
        TextOut.SelectedText = text;
    }

    public void CollapseSidebarForCapture()
    {
        _ajustes.ShowList = false;
        ApplySidebarMode();
    }

    public void ShowDropOverlayForCapture()
    {
        DropTitle.Text = "Suelta para leer 3 archivos";
        DropDetail.Text = "1 archivo no es foto ni PDF y se omitirá.";
        DropDetail.Visibility = Visibility.Visible;
        DropOverlay.Visibility = Visibility.Visible;
    }

    public void SaveSnapshot(string path) => SaveElement(Root, path);

    /// <summary>Guarda como imagen el menú «Más» y la ayuda.</summary>
    public async Task SaveFloatingForCapture(string basePath)
    {
        OnMoreClick(this, new RoutedEventArgs());
        await Task.Delay(400);
        SaveElement(MoreMenu, basePath + "-menu.png");
        MoreMenu.IsOpen = false;

        var help = Dialogos.CreateHelp(this);
        help.Show();
        await Task.Delay(400);
        SaveElement((FrameworkElement)help.Content, basePath + "-ayuda.png", Brushes.White);
        help.Close();
    }

    static void SaveElement(FrameworkElement element, string path, Brush? background = null)
    {
        element.UpdateLayout();
        int w = (int)Math.Ceiling(element.ActualWidth), h = (int)Math.Ceiling(element.ActualHeight);
        var rtb = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
        if (background != null)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(background, null, new Rect(0, 0, w, h));
            rtb.Render(dv);
        }
        rtb.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }
}
