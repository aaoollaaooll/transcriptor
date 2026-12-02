using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Transcriptor;

/// <summary>
/// Ordenar la lista de documentos: arrastrar, Alt+↑/Alt+↓, clic derecho y «Ordenar».
/// El orden de la lista es el orden en que se leen y se juntan en «Todos juntos».
/// </summary>
public partial class MainWindow
{
    const string DocDragFormat = "Transcriptor.Documento";
    DocumentItem? _dragDoc;
    Point _dragStart;
    InsertionAdorner? _dropAdorner;
    /// <summary>Mientras se reordena, cambiar la selección no debe mover el texto.</summary>
    bool _syncingSelection;

    /// <summary>Pone el número de lugar (1, 2, 3…) a cada documento.</summary>
    void Renumber()
    {
        bool show = _docs.Count >= 2;
        for (int i = 0; i < _docs.Count; i++) _docs[i].SetPosition(i + 1, show);
    }

    void MoveDocument(DocumentItem doc, int newIndex)
    {
        int old = _docs.IndexOf(doc);
        if (old < 0) return;
        newIndex = Math.Clamp(newIndex, 0, _docs.Count - 1);
        if (old == newIndex) return;
        _docs.Move(old, newIndex);
        AfterReorder(doc);
    }

    void AfterReorder(DocumentItem? focus)
    {
        if (focus != null)
        {
            _syncingSelection = true;
            DocList.SelectedItem = focus;
            _syncingSelection = false;
            DocList.ScrollIntoView(focus);
        }
        if (_combined)
        {
            _combineTimer.Stop();
            ShowCombined(scrollTo: focus);
        }
        else
        {
            RefreshChrome();
        }
        MarkListDirty();
    }

    void MoveSelected(int delta)
    {
        if (Selected is { } doc) MoveDocument(doc, _docs.IndexOf(doc) + delta);
    }

    void MoveSelectedToEnd(bool toStart)
    {
        if (Selected is { } doc) MoveDocument(doc, toStart ? 0 : _docs.Count - 1);
    }

    void SortDocuments(Comparison<DocumentItem> compare, string done)
    {
        var sorted = _docs.OrderBy(d => d, Comparer<DocumentItem>.Create(compare)).ToList(); // OrderBy respeta empates
        for (int i = 0; i < sorted.Count; i++)
        {
            int at = _docs.IndexOf(sorted[i]);
            if (at != i) _docs.Move(at, i);
        }
        AfterReorder(Selected);
        ShowNotice(done, NoticeKind.Info);
    }

    void OnSortClick(object sender, RoutedEventArgs e)
    {
        int i = Selected == null ? -1 : _docs.IndexOf(Selected);
        var menu = new ContextMenu { PlacementTarget = SortButton, Placement = PlacementMode.Bottom };
        AddMenuItem(menu, "Ordenar por nombre (1, 2, 3…)", "", null,
            () => SortDocuments((a, b) => NaturalCompare(a.DisplayName, b.DisplayName), "Lista ordenada por nombre."), _docs.Count > 1);
        AddMenuItem(menu, "Ordenar por fecha del archivo (el más antiguo primero)", "", null,
            () => SortDocuments((a, b) => FileDate(a).CompareTo(FileDate(b)), "Lista ordenada por fecha del archivo."), _docs.Count > 1);
        AddMenuItem(menu, "Invertir el orden", "", null, () =>
        {
            var before = _docs.ToList();
            SortDocuments((a, b) => before.IndexOf(b).CompareTo(before.IndexOf(a)), "Se invirtió el orden de la lista.");
        }, _docs.Count > 1);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Subir el documento elegido", "", "Alt+↑", () => MoveSelected(-1), i > 0);
        AddMenuItem(menu, "Bajar el documento elegido", "", "Alt+↓", () => MoveSelected(1), i >= 0 && i < _docs.Count - 1);
        menu.IsOpen = true;
    }

    /// <summary>Menú del clic derecho sobre un documento de la lista.</summary>
    void BuildDocListMenu()
    {
        var menu = new ContextMenu();
        var up = AddMenuItem(menu, "Subir", "", "Alt+↑", () => MoveSelected(-1));
        var down = AddMenuItem(menu, "Bajar", "", "Alt+↓", () => MoveSelected(1));
        var first = AddMenuItem(menu, "Mover al principio", "", null, () => MoveSelectedToEnd(toStart: true));
        var last = AddMenuItem(menu, "Mover al final", "", null, () => MoveSelectedToEnd(toStart: false));
        menu.Items.Add(new Separator());
        var remove = AddMenuItem(menu, "Quitar de la lista", "", "Supr", () => OnRemoveClick(this, new RoutedEventArgs()));
        menu.Opened += (_, _) =>
        {
            int i = Selected == null ? -1 : _docs.IndexOf(Selected);
            up.IsEnabled = first.IsEnabled = i > 0;
            down.IsEnabled = last.IsEnabled = i >= 0 && i < _docs.Count - 1;
            remove.IsEnabled = i >= 0;
        };
        DocList.ContextMenu = menu;
        DocList.ContextMenuOpening += (_, e) => { if (_docs.Count == 0) e.Handled = true; };
    }

    static MenuItem AddMenuItem(ContextMenu menu, string header, string glyph, string? gesture, Action action, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            Icon = new TextBlock { Text = glyph },
            InputGestureText = gesture ?? "",
            IsEnabled = enabled,
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    // ----- Comparaciones -----

    /// <summary>Como el Explorador de Windows: «2» va antes que «10».</summary>
    static int NaturalCompare(string a, string b) => StrCmpLogicalW(a, b);

    static string NaturalKey(string path) => Path.GetFileName(path);

    static DateTime FileDate(DocumentItem d)
    {
        try
        {
            return d.Source.FilePath is { } path && File.Exists(path) ? File.GetLastWriteTime(path) : DateTime.MaxValue;
        }
        catch { return DateTime.MaxValue; }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);

    // ----- Arrastrar dentro de la lista -----

    void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragDoc = null;
        var source = e.OriginalSource as DependencyObject;
        if (IsInside<ButtonBase>(source) || IsInside<ScrollBar>(source)) return;
        if (ItemsControl.ContainerFromElement(DocList, source) is ListBoxItem { DataContext: DocumentItem doc })
        {
            _dragDoc = doc;
            _dragStart = e.GetPosition(DocList);
        }
    }

    void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragDoc == null) return;
        if (e.LeftButton != MouseButtonState.Pressed || _docs.Count < 2)
        {
            _dragDoc = null;
            return;
        }
        var p = e.GetPosition(DocList);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var doc = _dragDoc;
        _dragDoc = null;
        try { DragDrop.DoDragDrop(DocList, new DataObject(DocDragFormat, doc), DragDropEffects.Move); }
        finally { RemoveDropAdorner(); }
    }

    void OnListDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DocDragFormat)) return; // los archivos de fuera los atiende la ventana
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        var p = e.GetPosition(DocList);
        DropTarget(p, out double y);
        ShowDropAdorner(y);
        AutoScrollList(p);
    }

    void OnListDragLeave(object sender, DragEventArgs e)
    {
        var p = e.GetPosition(DocList);
        if (p.X < 0 || p.Y < 0 || p.X > DocList.ActualWidth || p.Y > DocList.ActualHeight) RemoveDropAdorner();
    }

    void OnListDrop(object sender, DragEventArgs e)
    {
        RemoveDropAdorner();
        if (e.Data.GetData(DocDragFormat) is not DocumentItem doc) return;
        e.Handled = true;
        int target = DropTarget(e.GetPosition(DocList), out _);
        int old = _docs.IndexOf(doc);
        if (old < 0) return;
        if (target > old) target--;
        MoveDocument(doc, target);
    }

    /// <summary>Lugar de la lista donde caería el documento, y la altura de la rayita que lo indica.</summary>
    int DropTarget(Point p, out double lineY)
    {
        lineY = 0;
        for (int i = 0; i < _docs.Count; i++)
        {
            if (DocList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem c || !c.IsVisible) continue;
            double top = c.TranslatePoint(new Point(0, 0), DocList).Y;
            if (p.Y < top + c.ActualHeight / 2)
            {
                lineY = top;
                return i;
            }
            lineY = top + c.ActualHeight;
        }
        return _docs.Count;
    }

    void AutoScrollList(Point p)
    {
        if (FindChild<ScrollViewer>(DocList) is not { } sv) return;
        const double edge = 28;
        if (p.Y < edge) sv.ScrollToVerticalOffset(sv.VerticalOffset - 6);
        else if (p.Y > DocList.ActualHeight - edge) sv.ScrollToVerticalOffset(sv.VerticalOffset + 6);
    }

    void ShowDropAdorner(double y)
    {
        if (_dropAdorner == null)
        {
            var layer = AdornerLayer.GetAdornerLayer(DocList);
            if (layer == null) return;
            _dropAdorner = new InsertionAdorner(DocList, Res("AccentBrush"));
            layer.Add(_dropAdorner);
        }
        _dropAdorner.Y = y;
    }

    void RemoveDropAdorner()
    {
        if (_dropAdorner == null) return;
        AdornerLayer.GetAdornerLayer(DocList)?.Remove(_dropAdorner);
        _dropAdorner = null;
    }

    static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>La rayita azul que marca dónde va a quedar el documento al soltarlo.</summary>
    sealed class InsertionAdorner : Adorner
    {
        readonly Brush _brush;
        readonly Pen _pen;
        double _y;

        public InsertionAdorner(UIElement adorned, Brush brush) : base(adorned)
        {
            IsHitTestVisible = false;
            _brush = brush;
            _pen = new Pen(brush, 2.5);
            _pen.Freeze();
        }

        public double Y
        {
            get => _y;
            set
            {
                if (_y == value) return;
                _y = value;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            double y = Math.Clamp(_y, 2, Math.Max(2, size.Height - 2));
            dc.DrawLine(_pen, new Point(8, y), new Point(size.Width - 6, y));
            dc.DrawEllipse(_brush, null, new Point(6, y), 3.5, 3.5);
        }
    }
}
