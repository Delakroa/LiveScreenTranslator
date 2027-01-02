using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace LiveScreenTranslator.Reader;

// Это отдельное приложение без канала передачи текста в переводчик.
internal sealed class WritingPad : Window
{
    internal WritingPad()
    {
        Title = "Окно для своей фразы";
        Width = 620;
        Height = 410;
        MinWidth = 350;
        MinHeight = 210;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // На рабочем поле нет служебной надписи, которую OCR мог бы принять за текст игрока.
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 36, ResizeBorderThickness = new Thickness(5),
            UseAeroCaptionButtons = false, GlassFrameThickness = new Thickness(0)
        });
        var title = new Grid { Height = 36, Background = new SolidColorBrush(Color.FromRgb(22, 31, 41)) };
        title.Children.Add(new Border
        {
            Width = 48, Height = 4, Background = Brushes.SlateGray, CornerRadius = new CornerRadius(2)
        });
        var close = new Button
        {
            Content = "\uE8BB", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12,
            Width = 42, Foreground = Brushes.White, Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right, BorderThickness = new Thickness(0),
            ToolTip = "Закрыть окно"
        };
        close.Click += (_, _) => Close();
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        title.Children.Add(close);
        DockPanel.SetDock(title, Dock.Top);
        var editor = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(24),
            FontFamily = new FontFamily("Segoe UI"), FontSize = 26, BorderThickness = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White,
            Foreground = Brushes.Black
        };
        Content = new DockPanel { Children = { title, editor } };
        Loaded += (_, _) => editor.Focus();
    }
}
