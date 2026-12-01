using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Transcriptor;

/// <summary>Ventanita para escribir la contraseña de un PDF protegido.</summary>
public static class PasswordPrompt
{
    public static string? Ask(Window owner, string fileName, bool wrongBefore)
    {
        var res = Application.Current.Resources;
        var box = new PasswordBox { FontSize = 17, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = "Abrir", IsDefault = true, MinWidth = 110, Style = (Style)res["PrimaryButton"] };
        var cancel = new Button
        {
            Content = "Cancelar", IsCancel = true, MinWidth = 110, Margin = new Thickness(10, 0, 0, 0),
            Style = (Style)res["BaseButton"],
        };

        var panel = new StackPanel { Margin = new Thickness(26), Width = 420 };
        panel.Children.Add(new TextBlock { Text = "Este PDF tiene contraseña", FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = $"«{fileName}» está protegido. Escribe su contraseña para poder leerlo.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = (Brush)res["MutedBrush"],
        });
        if (wrongBefore)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "La contraseña no fue correcta. Intenta de nuevo.", FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)res["ErrBrush"], Margin = new Thickness(0, 10, 0, 0),
            });
        }
        panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        var win = new Window
        {
            Title = "Contraseña del PDF",
            Content = panel,
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            FontFamily = owner.FontFamily,
            FontSize = 15,
            Background = Brushes.White,
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => box.Focus();
        return win.ShowDialog() == true ? box.Password : null;
    }
}
