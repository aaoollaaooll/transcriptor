using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Transcriptor;

/// <summary>Ventanas pequeñas hechas en código: la ayuda.</summary>
public static class Dialogos
{
    public static void ShowHelp(Window owner) => CreateHelp(owner).ShowDialog();

    public static Window CreateHelp(Window owner)
    {
        var res = Application.Current.Resources;
        var muted = (Brush)res["MutedBrush"];

        var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 22), Width = 520 };
        panel.Children.Add(new TextBlock { Text = "Cómo usar Transcriptor", FontSize = 21, FontWeight = FontWeights.SemiBold });

        string[] steps =
        {
            "Abre o arrastra fotos y PDFs a la ventana. También puedes pegar una captura con Ctrl+V.",
            "Espera unos segundos: cada documento se lee aquí mismo, uno por uno. Puedes ir revisando mientras termina.",
            "Compara el texto con el original de la izquierda. Al bajar por el texto, la página original lo sigue.",
            "Corrige lo que haga falta directamente en el texto. Las palabras dudosas se subrayan en rojo.",
            "Copia el texto o guárdalo en Word. En «Más» puedes guardar todos los documentos de una vez.",
            "Para leer varios documentos como uno solo: acomódalos en la lista (arrástralos, usa Alt+↑ y Alt+↓, o el botón de ordenar) y pulsa «Todos juntos». Se copian y guardan en ese orden.",
            "Para hacer un PDF con varias fotos o PDFs, usa «Crear un PDF»: eliges cuáles van, en qué orden y el tamaño de hoja.",
            "Lo leído se queda en la lista aunque cierres el programa. Cuando ya no lo necesites, usa «Borrar todo» (en «Más» o en la papelera junto a la lista).",
        };
        for (int i = 0; i < steps.Length; i++)
        {
            var row = new Grid { Margin = new Thickness(0, i == 0 ? 16 : 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var num = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 12, 0),
                Background = (Brush)res["AccentSoftBrush"], VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(), FontWeight = FontWeights.SemiBold, Foreground = (Brush)res["AccentBrush"],
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var text = new TextBlock { Text = steps[i], TextWrapping = TextWrapping.Wrap, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            row.Children.Add(num);
            row.Children.Add(text);
            panel.Children.Add(row);
        }

        panel.Children.Add(new TextBlock { Text = "Atajos de teclado", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 22, 0, 6) });
        (string keys, string what)[] shortcuts =
        {
            ("Ctrl + O", "Abrir archivos"),
            ("Ctrl + V", "Pegar una imagen copiada"),
            ("Ctrl + Mayús + C", "Copiar todo el texto"),
            ("Ctrl + S", "Guardar en Word"),
            ("Ctrl + + / Ctrl + −", "Letra más grande o más chica"),
            ("Ctrl + rueda del ratón", "En el texto: tamaño de letra. En el original: acercar o alejar"),
            ("Ctrl + Av Pág / Re Pág", "Página siguiente o anterior"),
            ("Doble clic en el original", "Ajustar la página al ancho"),
            ("Supr", "Quitar de la lista el documento elegido"),
            ("Ctrl + B", "Contraer o expandir la barra lateral"),
            ("Alt + ↑ / Alt + ↓", "Subir o bajar en la lista el documento elegido"),
            ("Ctrl + J", "Ver todos los documentos juntos, en el orden de la lista"),
        };
        var table = new Grid();
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        table.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < shortcuts.Length; i++)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = new TextBlock { Text = shortcuts[i].keys, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Margin = new Thickness(0, 3, 12, 3) };
            var w = new TextBlock { Text = shortcuts[i].what, FontSize = 13.5, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
            Grid.SetRow(k, i);
            Grid.SetRow(w, i);
            Grid.SetColumn(w, 1);
            table.Children.Add(k);
            table.Children.Add(w);
        }
        panel.Children.Add(table);

        panel.Children.Add(new TextBlock
        {
            Text = "Privacidad: todo se procesa en esta computadora y el programa no usa internet. El texto leído se guarda solo aquí, en tu usuario de Windows; las contraseñas de los PDF nunca se guardan.",
            TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Foreground = (Brush)res["OkBrush"], Margin = new Thickness(0, 18, 0, 0),
        });

        var close = new Button
        {
            Content = "Entendido", IsDefault = true, IsCancel = true, MinWidth = 120,
            Style = (Style)res["PrimaryButton"], HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0),
        };
        panel.Children.Add(close);

        var win = new Window
        {
            Title = "Ayuda — Transcriptor",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            MaxHeight = SystemParameters.WorkArea.Height * 0.9,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            FontFamily = owner.FontFamily,
            Foreground = (Brush)res["InkBrush"],
            Background = Brushes.White,
        };
        close.Click += (_, _) => win.Close();
        return win;
    }
}
