using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VeriArc.Gui;

/// <summary>パスワード入力 (XAML を使わない小さなダイアログ)。</summary>
public sealed class PasswordDialog : Window
{
    private readonly PasswordBox _box = new() { Margin = new Thickness(0, 10, 0, 0), MinWidth = 320 };
    private readonly TextBox _plain = new() { Margin = new Thickness(0, 10, 0, 0), MinWidth = 320, Visibility = Visibility.Collapsed };

    private PasswordDialog(string archiveName, bool retry)
    {
        Title = "パスワード - VeriArc";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18), MaxWidth = 460 };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = retry ? "パスワードが違います" : "パスワードが必要です", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(head);
        var cap = new TextBlock { Text = $"「{archiveName}」は暗号化されています。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        cap.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        root.Children.Add(cap);
        root.Children.Add(_box);
        root.Children.Add(_plain);
        var show = new CheckBox { Content = "パスワードを表示する", Margin = new Thickness(0, 8, 0, 0) };
        show.Checked += (_, _) => { _plain.Text = _box.Password; _box.Visibility = Visibility.Collapsed; _plain.Visibility = Visibility.Visible; _plain.Focus(); };
        show.Unchecked += (_, _) => { _box.Password = _plain.Text; _plain.Visibility = Visibility.Collapsed; _box.Visibility = Visibility.Visible; _box.Focus(); };
        root.Children.Add(show);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(24, 6, 24, 6), Margin = new Thickness(0, 0, 8, 0) };
        ok.SetResourceReference(StyleProperty, "AccentButtonStyle");
        ok.Click += (_, _) => { DialogResult = true; };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, Padding = new Thickness(18, 6, 18, 6) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => _box.Focus();
    }

    private string Value => _plain.Visibility == Visibility.Visible ? _plain.Text : _box.Password;

    /// <summary>入力されたパスワード。キャンセルなら null。</summary>
    public static string? Ask(Window? owner, string archiveName, bool retry)
    {
        var dlg = new PasswordDialog(archiveName, retry);
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.Topmost = owner == null || !owner.IsVisible;
        return dlg.ShowDialog() == true ? dlg.Value : null;
    }
}
