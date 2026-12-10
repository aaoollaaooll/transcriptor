using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Transcriptor.Services;

namespace Transcriptor;

/// <summary>Lo que se eligió en «Crear un PDF»: el orden de todos, cuáles van y el tamaño de hoja.</summary>
public sealed record CrearPdfChoice(IReadOnlyList<DocumentItem> Order, IReadOnlyList<DocumentItem> Included, PdfPageSize Size);

/// <summary>
/// Ventana «Crear un PDF»: muestra los documentos en el orden de la lista, con casillas para elegir
/// cuáles van y flechas para cambiar el orden (el mismo orden de la lista).
/// </summary>
public static class CrearPdfDialog
{
    public static CrearPdfChoice? Ask(Window owner, IReadOnlyList<DocumentItem> docs, PdfPageSize size)
    {
        var win = Create(owner, docs, size, out var result);
        return win.ShowDialog() == true ? result() : null;
    }

    public static Window Create(Window owner, IReadOnlyList<DocumentItem> docs, PdfPageSize size, out Func<CrearPdfChoice?> result)
    {
        var res = Application.Current.Resources;
        var muted = (Brush)res["MutedBrush"];
        var order = docs.ToList();
        var included = new HashSet<DocumentItem>(docs);

        var panel = new StackPanel { Margin = new Thickness(26, 22, 26, 20), Width = 560 };
        panel.Children.Add(new TextBlock { Text = "Crear un PDF", FontSize = 21, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Se juntan en este orden, de arriba hacia abajo. Usa las flechas para cambiarlo y quita la palomita de los que no quieras.",
            TextWrapping = TextWrapping.Wrap, Foreground = muted, Margin = new Thickness(0, 6, 0, 12),
        });

        var rows = new StackPanel();
        var scroller = new ScrollViewer
        {
            Content = rows, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderBrush = (Brush)res["LineBrush"], BorderThickness = new Thickness(1), Padding = new Thickness(4),
        };
        panel.Children.Add(new Border
        {
            Child = scroller, CornerRadius = new CornerRadius(8), BorderBrush = (Brush)res["LineBrush"],
            BorderThickness = new Thickness(1), Padding = new Thickness(2),
        });
        scroller.BorderThickness = new Thickness(0);

        var summary = new TextBlock { Margin = new Thickness(2, 8, 0, 0), Foreground = muted, FontSize = 13.5 };
        panel.Children.Add(summary);

        // ----- Tamaño de hoja -----
        panel.Children.Add(new TextBlock
        {
            Text = "Tamaño de hoja para las fotos", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 6),
        });
        var sizes = new WrapPanel();
        RadioButton Option(string text, PdfPageSize value, string tip)
        {
            var rb = new RadioButton
            {
                Content = text, GroupName = "hoja", IsChecked = size == value, Margin = new Thickness(0, 2, 22, 2),
                VerticalContentAlignment = VerticalAlignment.Center, ToolTip = tip, FontSize = 14.5,
            };
            rb.Checked += (_, _) => size = value;
            sizes.Children.Add(rb);
            return rb;
        }
        Option("Carta", PdfPageSize.Carta, "Hoja tamaño carta (la más común en México)");
        Option("A4", PdfPageSize.A4, "Hoja A4");
        Option("Igual que la foto", PdfPageSize.ComoLaImagen, "Cada página del tamaño y forma de su foto, sin bordes blancos");
        panel.Children.Add(sizes);

        bool anyPdf = docs.Any(d => d.Source.IsPdf);
        panel.Children.Add(new TextBlock
        {
            Text = anyPdf
                ? "Las fotos quedan derechas y centradas en la hoja. Los PDF se agregan con sus páginas tal como están."
                : "Las fotos quedan derechas y centradas en la hoja.",
            TextWrapping = TextWrapping.Wrap, Foreground = muted, FontSize = 13.5, Margin = new Thickness(0, 6, 0, 0),
        });

        // ----- Botones -----
        var create = new Button
        {
            Content = "Crear PDF…", IsDefault = true, MinWidth = 130, Style = (Style)res["PrimaryButton"],
        };
        var cancel = new Button { Content = "Cancelar", IsCancel = true, MinWidth = 110, Margin = new Thickness(10, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(create);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        void Render()
        {
            rows.Children.Clear();
            for (int i = 0; i < order.Count; i++)
            {
                var doc = order[i];
                int index = i;
                var row = new Grid { Margin = new Thickness(4, 2, 4, 2), MinHeight = 40 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                label.Inlines.Add(new System.Windows.Documents.Run($"{i + 1}. ") { Foreground = muted });
                label.Inlines.Add(new System.Windows.Documents.Run(doc.DisplayName) { FontWeight = FontWeights.SemiBold });
                var check = new CheckBox
                {
                    Content = label, IsChecked = included.Contains(doc), VerticalAlignment = VerticalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14.5, ToolTip = doc.ToolTipText,
                };
                AutomationProperties.SetName(check, $"Incluir {doc.DisplayName}");
                check.Checked += (_, _) => { included.Add(doc); Refresh(); };
                check.Unchecked += (_, _) => { included.Remove(doc); Refresh(); };

                var kind = new TextBlock
                {
                    Text = doc.PagesLabel.Length > 0 ? $"{doc.TypeLabel} · {doc.PagesLabel}" : doc.TypeLabel,
                    Foreground = muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0),
                };
                var up = new Button
                {
                    Content = "", Style = (Style)res["IconButton"], IsEnabled = i > 0, ToolTip = "Subir",
                };
                var down = new Button
                {
                    Content = "", Style = (Style)res["IconButton"], IsEnabled = i < order.Count - 1, ToolTip = "Bajar",
                };
                AutomationProperties.SetName(up, $"Subir {doc.DisplayName}");
                AutomationProperties.SetName(down, $"Bajar {doc.DisplayName}");
                up.Click += (_, _) => Move(index, index - 1);
                down.Click += (_, _) => Move(index, index + 1);

                Grid.SetColumn(kind, 1);
                Grid.SetColumn(up, 2);
                Grid.SetColumn(down, 3);
                row.Children.Add(check);
                row.Children.Add(kind);
                row.Children.Add(up);
                row.Children.Add(down);
                rows.Children.Add(row);
            }
            Refresh();
        }

        void Move(int from, int to)
        {
            if (to < 0 || to >= order.Count) return;
            var doc = order[from];
            order.RemoveAt(from);
            order.Insert(to, doc);
            Render();
            // Deja el foco en la flecha del mismo documento para poder seguir moviéndolo.
            if (rows.Children[to] is Grid g) (g.Children[from > to ? 2 : 3] as Button)?.Focus();
        }

        void Refresh()
        {
            int n = included.Count;
            summary.Text = n == 0 ? "No hay ningún documento marcado."
                : n == 1 ? "Va 1 documento."
                : $"Van {n} documentos, en este orden.";
            create.IsEnabled = n > 0;
        }

        Render();

        var win = new Window
        {
            Title = "Crear un PDF — Transcriptor",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            MaxHeight = SystemParameters.WorkArea.Height * 0.92,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            FontFamily = owner.FontFamily,
            FontSize = 14.5,
            Foreground = (Brush)res["InkBrush"],
            Background = Brushes.White,
        };
        create.Click += (_, _) => win.DialogResult = true;
        result = () => new CrearPdfChoice(order, order.Where(included.Contains).ToList(), size);
        return win;
    }
}
