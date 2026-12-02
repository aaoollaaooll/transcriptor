using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Transcriptor.Services;

namespace Transcriptor;

/// <summary>
/// «Todos juntos»: todos los documentos de la lista como un solo texto, en el orden de la lista.
/// Cada documento empieza con «═══ Documento N de M: nombre ═══»; al copiar y guardar ese
/// encabezado se quita (salvo que se pidan los separadores). Es solo para leer, copiar y guardar:
/// las correcciones a mano se hacen en cada documento por separado.
/// </summary>
public partial class MainWindow
{
    bool _combined;
    /// <summary>Documento que se está leyendo en el texto junto (su original es el que se muestra).</summary>
    DocumentItem? _combinedDoc;
    readonly DispatcherTimer _combineTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    /// <summary>Documento cuyo original se muestra: el elegido o, en «Todos juntos», el que se está leyendo.</summary>
    DocumentItem? ViewDoc => _combined && _combinedDoc != null && _docs.Contains(_combinedDoc) ? _combinedDoc : Selected;

    void OnToggleCombinedClick(object sender, RoutedEventArgs e) => SetCombined(ToggleCombinedButton.IsChecked == true);

    void SetCombined(bool on)
    {
        if (on && _docs.Count < 2)
        {
            ToggleCombinedButton.IsChecked = false;
            ShowNotice("Para verlos juntos, primero agrega al menos dos documentos.", NoticeKind.Info);
            return;
        }
        _ajustes.CombinedView = on;
        _ajustes.Save();
        if (on == _combined)
        {
            RefreshChrome();
            return;
        }
        _combined = on;
        _combineTimer.Stop();
        if (on)
        {
            _combinedDoc = Selected ?? _docs.FirstOrDefault();
            ShowCombined(scrollTo: _combinedDoc);
            ShowNotice("Todos los documentos en un solo texto, en el orden de la lista. Para cambiar el orden, arrástralos en la lista.", NoticeKind.Info);
        }
        else
        {
            _combinedDoc = null;
            _shownDoc = null;
            ShowSelected();
        }
    }

    /// <summary>Con menos de dos documentos, «Todos juntos» se apaga solo.</summary>
    void CheckCombinedStillValid()
    {
        if (!_combined || _docs.Count >= 2) return;
        _combined = false;
        _combinedDoc = null;
        _combineTimer.Stop();
        _shownDoc = null;
    }

    /// <summary>Vuelve a armar el texto junto un momento después (mientras se leen páginas, no a cada una).</summary>
    void ScheduleCombinedRebuild()
    {
        if (!_combined) return;
        _combineTimer.Stop();
        _combineTimer.Start();
    }

    void OnCombineTimer()
    {
        _combineTimer.Stop();
        ShowCombined(keepScroll: true);
    }

    string BuildCombinedText()
    {
        string nl = Environment.NewLine;
        var sb = new StringBuilder();
        int n = _docs.Count;
        for (int i = 0; i < n; i++)
        {
            var d = _docs[i];
            if (i > 0) sb.Append(nl).Append(nl).Append(nl);
            sb.Append(TextFormatter.DocMarker(i + 1, n, d.DisplayName)).Append(nl).Append(nl);
            if (d.State == DocState.Failed)
            {
                sb.Append(TextFormatter.DocFailedNotice);
                continue;
            }
            if (!d.HasText)
            {
                sb.Append(d.State == DocState.Working ? TextFormatter.DocReadingNotice : TextFormatter.DocPendingNotice);
                continue;
            }
            sb.Append((d.EditedText ?? TextFormatter.Format(d.Pages, d.KnownPages, Fmt)).TrimEnd());
            int missing = d.KnownPages - d.Pages.Count;
            if (missing > 0 && d.State == DocState.Stopped) sb.Append(nl).Append(nl).Append(TextFormatter.DocIncompleteNotice(missing));
            else if (missing > 0 && d.State is DocState.Working or DocState.Waiting) sb.Append(nl).Append(nl).Append(TextFormatter.DocReadingNotice);
        }
        return sb.ToString();
    }

    /// <summary>Muestra el texto junto. <paramref name="scrollTo"/>: lleva el texto al inicio de ese documento.</summary>
    void ShowCombined(DocumentItem? scrollTo = null, bool keepScroll = false)
    {
        if (!_combined) return;
        if (_combinedDoc == null || !_docs.Contains(_combinedDoc)) _combinedDoc = Selected ?? _docs.FirstOrDefault();

        double offset = TextOut.VerticalOffset, hOffset = TextOut.HorizontalOffset;
        string text = BuildCombinedText();
        bool changed = text != TextOut.Text;
        if (changed)
        {
            _settingText = true;
            TextOut.Text = text;
            _settingText = false;
        }

        if (scrollTo != null)
        {
            Dispatcher.BeginInvoke(() => ScrollToDocInCombined(scrollTo), DispatcherPriority.Loaded);
        }
        else if (keepScroll)
        {
            if (changed)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    TextOut.ScrollToVerticalOffset(offset);
                    TextOut.ScrollToHorizontalOffset(hOffset);
                }, DispatcherPriority.Loaded);
            }
        }
        else
        {
            TextOut.ScrollToHome();
        }

        RefreshChrome();
        if (_combinedDoc != null) RequestPreview(_combinedDoc);
    }

    void ScrollToDocInCombined(DocumentItem doc)
    {
        if (!_combined || !_docs.Contains(doc)) return;
        int number = _docs.IndexOf(doc) + 1;
        var marker = TextFormatter.FindDocMarkers(TextOut.Text).FirstOrDefault(m => m.Doc == number);
        if (marker.Doc != number) return;
        _combinedDoc = doc;
        doc.ViewPage = 1;
        ScrollTextTo(marker.Index);
        UpdateOriginalTitle();
        UpdatePageNav(doc);
        RequestPreview(doc);
    }

    /// <summary>Dónde empieza en el texto esa página de ese documento (o el documento, si es la página 1).</summary>
    int? TextIndexOf(DocumentItem doc, int page)
    {
        string text = TextOut.Text;
        if (!_combined)
        {
            var m = TextFormatter.FindPageMarkers(text).FirstOrDefault(x => x.Page == page);
            return m.Page == page ? m.Index : null;
        }
        int number = _docs.IndexOf(doc) + 1;
        var docs = TextFormatter.FindDocMarkers(text);
        int k = docs.FindIndex(x => x.Doc == number);
        if (k < 0) return null;
        int start = docs[k].Index, end = k + 1 < docs.Count ? docs[k + 1].Index : text.Length;
        if (page <= 1) return start;
        var pm = TextFormatter.FindPageMarkers(text).FirstOrDefault(x => x.Page == page && x.Index > start && x.Index < end);
        return pm.Page == page ? pm.Index : null;
    }

    /// <summary>Qué documento y qué página hay en esa posición del texto junto.</summary>
    (DocumentItem? Doc, int Page) LocateInCombined(int index)
    {
        string text = TextOut.Text;
        var docs = TextFormatter.FindDocMarkers(text);
        if (docs.Count == 0) return (null, 1);
        var current = docs.LastOrDefault(x => x.Index <= index);
        if (current.Doc == 0) current = docs[0];
        if (current.Doc < 1 || current.Doc > _docs.Count) return (null, 1);
        int page = 1;
        foreach (var m in TextFormatter.FindPageMarkers(text))
        {
            if (m.Index < current.Index) continue;
            if (m.Index <= index) page = m.Page;
            else break;
        }
        return (_docs[current.Doc - 1], page);
    }

    void UpdateCombinedHeader()
    {
        int pages = _docs.Sum(d => d.KnownPages);
        DocTitle.Text = "Todos juntos";
        DocTitle.ToolTip = null;
        DocSubtitle.Text = $"{_docs.Count} documentos en el orden de la lista"
                           + (pages > 0 ? $" · {pages} página{(pages == 1 ? "" : "s")}" : "");
    }

    void UpdateOriginalTitle()
    {
        var doc = ViewDoc;
        OriginalTitle.Text = _combined && doc != null ? $"Original · {doc.Position}. {doc.DisplayName}" : "Original";
        OriginalTitle.ToolTip = _combined ? doc?.ToolTipText : null;
    }

    void UpdateCombinedFooter()
    {
        var parts = new List<string>();
        int words = TextFormatter.CountWords(TextOut.Text);
        parts.Add($"{words.ToString("N0", Es)} palabra{(words == 1 ? "" : "s")}");
        int pending = _docs.Count(d => d.State is DocState.Waiting or DocState.Working);
        if (pending > 0) parts.Add(pending == 1 ? "falta 1 documento por leer" : $"faltan {pending} documentos por leer");
        int failed = _docs.Count(d => d.State == DocState.Failed);
        if (failed > 0) parts.Add(failed == 1 ? "1 no se pudo leer" : $"{failed} no se pudieron leer");
        parts.Add("solo para leer: para corregir, desactiva «Todos juntos» y elige el documento");
        FooterInfo.Text = Capitalize(string.Join("  ·  ", parts));
        FooterInfo.ToolTip = FooterInfo.Text;
    }

    bool CombinedCanCopy => _docs.Any(d => d.HasText);
    bool CombinedCanSave => CombinedCanCopy && !_docs.Any(d => d.State is DocState.Waiting or DocState.Working);

    /// <summary>Lleva el texto a esa posición (la pone arriba, con un pequeño margen).</summary>
    void ScrollTextTo(int index)
    {
        _syncFromOriginal = true;
        TextOut.ScrollToLine(TextOut.GetLineIndexFromCharacterIndex(index));
        TextOut.UpdateLayout();
        var rect = TextOut.GetRectFromCharacterIndex(index);
        if (!rect.IsEmpty) TextOut.ScrollToVerticalOffset(Math.Max(0, TextOut.VerticalOffset + rect.Top - 14));
        Dispatcher.BeginInvoke(() => _syncFromOriginal = false, DispatcherPriority.Background);
    }
}
