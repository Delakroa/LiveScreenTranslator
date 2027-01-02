using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace LiveScreenTranslator.Reader;

internal enum WritingState { None, Empty, Typing, Cyrillic, Ready }

// Содержимое редактора не передаётся переводчику. Окно сообщает лишь режим ввода
// и номер изменения, чтобы отозвать предыдущий результат до очередного кадра.
internal sealed class WritingPad : Window
{
    private const string Property = "LiveScreenTranslator.WritingPad.State.1";
    internal const int TextSize = 26;
    internal static long Stamp(Source source) => source.IsMonitor ? 0 : (long)GetProp(source.Handle, Property);
    internal static WritingState StateOf(long stamp) => (WritingState)(stamp & 7);
    internal static int HeaderPixels(Source source) => (int)Math.Ceiling(36 * GetDpiForWindow(source.Handle) / 96d);

    [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)]
    private static extern nint GetProp(nint handle, string key);
    [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(nint handle, string key, nint value);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    internal WritingPad()
    {
        Title = "Окно для своей фразы";
        Width = 620;
        Height = 410;
        MinWidth = 350;
        MinHeight = 210;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 36, ResizeBorderThickness = new Thickness(5),
            UseAeroCaptionButtons = false, GlassFrameThickness = new Thickness(0)
        });
        var title = new Grid { Height = 36, Background = new SolidColorBrush(Color.FromRgb(22, 31, 41)) };
        var hint = new TextBlock
        {
            Margin = new Thickness(15, 0, 45, 0), Foreground = Brushes.Aquamarine,
            VerticalAlignment = VerticalAlignment.Center, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.Children.Add(hint);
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
            FontFamily = new FontFamily("Segoe UI"), FontSize = TextSize, BorderThickness = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White,
            Foreground = Brushes.Black
        };
        Content = new DockPanel { Children = { title, editor } };
        long revision = 0;
        var pause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        void SetState(WritingState state, string message)
        {
            if (Desktop.Handle(this) == 0) return;
            SetProp(Desktop.Handle(this), Property, (nint)(++revision * 8 + (int)state));
            hint.Text = message;
            hint.Foreground = state == WritingState.Cyrillic ? Brushes.Wheat : Brushes.Aquamarine;
            editor.CaretBrush = state == WritingState.Ready ? Brushes.Transparent : Brushes.Black;
        }
        void Editing()
        {
            pause.Stop();
            if (string.IsNullOrWhiteSpace(editor.Text))
                SetState(WritingState.Empty, "Введите фразу на английском");
            else if (editor.Text.Any(c => c is >= '\u0400' and <= '\u052f'))
                SetState(WritingState.Cyrillic, "Есть кириллица. Введите фразу на английском");
            else
            {
                SetState(WritingState.Typing, "Перевод появится после паузы");
                pause.Start();
            }
        }
        pause.Tick += (_, _) =>
        {
            pause.Stop();
            if (editor.SelectionLength == 0)
                SetState(WritingState.Ready, "Английский → русский  ·  Щёлкните по тексту для правки");
        };
        editor.TextChanged += (_, _) => Editing();
        editor.SelectionChanged += (_, _) => Editing();
        editor.PreviewMouseDown += (_, _) => Editing();
        Loaded += (_, _) => { editor.Focus(); Editing(); };
        Closed += (_, _) => pause.Stop();
    }
}
