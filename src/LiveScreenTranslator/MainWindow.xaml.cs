using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LiveScreenTranslator.Scene;

namespace LiveScreenTranslator;

public partial class MainWindow : Window
{
    private static readonly Brush Mint = BrushOf("#86E3CC");
    private static readonly Brush Muted = BrushOf("#9BABB8");
    private static readonly Brush Amber = BrushOf("#F3D297");
    private static readonly Brush Copper = BrushOf("#CE9956");
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private static readonly Brush Selected = BrushOf("#203E3C");
    private static readonly Brush Normal = BrushOf("#202B37");
    private static readonly Brush BorderColor = BrushOf("#334150");

    private bool _near = true, _open, _monitor, _full;
    private WindowState _beforeFull;
    private Rect _restore;
    private Captions _captions = new(1);
    private LiveTranslation? _translation;
    internal LiveTranslation Translation => _translation!;

    public MainWindow()
    {
        InitializeComponent();
        // На неподвижном окне Windows может приостановить выдачу кадров.
        // Контрольная метка под переводом не зависит от состояния двери.
        _pulse.Tick += (_, _) => ControlMark.Fill = ControlMark.Fill == Amber ? Copper : Amber;
        Loaded += OnLoaded;
        DpiChanged += (_, e) =>
        {
            _captions = new Captions(e.NewDpi.DpiScaleX);
            DrawScene();
            RequestLayout();
        };
        LocationChanged += (_, _) => RequestLayout();
        SizeChanged += (_, _) => RequestLayout();
        StateChanged += (_, _) => RequestLayout();
        Activated += (_, _) =>
        {
            if (_resume && _translation is not null)
            {
                _resume = false;
                if (_monitor && Desktop.Monitor(Desktop.Handle(this)) != _selectedMonitor)
                    Stopped("Выберите монитор заново после перемещения окна.");
                else
                    SelectSource(_monitor);
            }
            RequestLayout();
        };
        Deactivated += (_, _) =>
        {
            if (_translation?.Running != true)
                return;
            _resume = true;
            _translation.Stop();
            _pulse.Stop();
            Led.Fill = Muted;
            Status.Text = "Пауза";
            Details.Text = "Окно неактивно";
        };
        PreviewKeyDown += OnKey;
        Closing += (_, _) =>
        {
            _pulse.Stop();
            _translation?.Dispose();
            _translation = null;
        };
    }

    private static Brush BrushOf(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _captions = new Captions(VisualTreeHelper.GetDpi(this).DpiScaleX);
        DrawScene();
        try
        {
            _translation = new LiveTranslation(this, GoalSlot, ActionSlot, Report, Stopped);
            // Система должна успеть показать HWND до вызова CreateForWindow.
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_translation is not null && IsActive && !Translation.Running)
                    SelectSource(false);
                else if (!IsActive)
                    _resume = true;
            });
        }
        catch (Exception)
        {
            Stopped("Не удалось создать слой перевода. Проверьте поддержку окон Windows.");
            Toggle.IsEnabled = WindowButton.IsEnabled = MonitorButton.IsEnabled = false;
        }
    }

    private bool _updating, _resume;
    private nint _selectedMonitor;
    private void RequestLayout()
    {
        if (_updating || _translation is null)
            return;
        _updating = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _updating = false;
            _translation?.UpdateGeometry(_captions);
        });
    }

    internal void SelectSource(bool monitor)
    {
        _monitor = monitor;
        if (monitor)
            _selectedMonitor = Desktop.Monitor(Desktop.Handle(this));
        Indicate(WindowButton, !monitor);
        Indicate(MonitorButton, monitor);
        Notice.Visibility = Visibility.Collapsed;
        Led.Fill = Amber;
        Status.Text = "Захват";
        Details.Text = "Ищем надписи…";
        Toggle.Content = "Остановить";
        _pulse.Start();
        Translation.Start(monitor, _captions);

        static void Indicate(Button button, bool active)
        {
            button.Background = active ? Selected : Normal;
            button.BorderBrush = active ? Mint : BorderColor;
            button.Foreground = active ? Mint : Brushes.White;
        }
    }

    private void Report(bool found, Cue command)
    {
        Led.Fill = found ? Mint : Amber;
        Status.Text = found ? "Перевод на ПК" : "Захват";
        Details.Text = !found ? "Ищем надписи…" : command == Cue.None ? "1 надпись" : "2 надписи";
    }

    private void Stopped(string? message)
    {
        _pulse.Stop();
        Toggle.Content = "Начать перевод";
        Status.Text = message is null ? "Остановлено" : "Нет захвата";
        Led.Fill = message is null ? Muted : Amber;
        Details.Text = "Английский текст";
        NoticeText.Text = message ?? "";
        Notice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ToggleTranslation()
    {
        if (_translation is null)
            return;
        if (Translation.Running)
        {
            Translation.Stop();
            Stopped(null);
        }
        else
            SelectSource(_monitor);
    }

    private void DrawScene()
    {
        Art.SetView(_open, _near);
        GoalSlot.Source = _captions[Cue.Goal].English;
        ActionSlot.Source = _captions[_open ? Cue.Close : Cue.Open].English;
        Prompt.Opacity = _near ? 1 : 0;
        Prompt.IsHitTestVisible = _near;
        DistanceLabel.Text = _near ? "Отойти" : "Подойти";
    }

    internal void Act()
    {
        if (!_near)
            return;
        _open = !_open;
        DrawScene();
    }

    internal void MovePlayer()
    {
        _near = !_near;
        DrawScene();
    }

    internal void ToggleFull()
    {
        _full = !_full;
        if (_full)
        {
            _beforeFull = WindowState;
            _restore = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            TitleBar.Visibility = Tools.Visibility = Footer.Visibility = Visibility.Collapsed;
            ExitFull.Visibility = Visibility.Visible;
            var bounds = Desktop.MonitorBounds(Desktop.Monitor(Desktop.Handle(this)));
            Desktop.Position(Desktop.Handle(this), new Int32Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        }
        else
        {
            TitleBar.Visibility = Tools.Visibility = Footer.Visibility = Visibility.Visible;
            ExitFull.Visibility = Visibility.Collapsed;
            ResizeMode = ResizeMode.CanResize;
            Left = _restore.Left;
            Top = _restore.Top;
            Width = _restore.Width;
            Height = _restore.Height;
            WindowState = _beforeFull;
        }
        RequestLayout();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None)
            return;
        if (e.Key is Key.E or Key.Space or Key.F11 or Key.Escape)
        {
            e.Handled = true;
            if (e.IsRepeat)
                return;
            switch (e.Key)
            {
                case Key.E: Act(); break;
                case Key.Space: MovePlayer(); break;
                case Key.F11: ToggleFull(); break;
                case Key.Escape when _full: ToggleFull(); break;
                case Key.Escape when _translation?.Running == true: ToggleTranslation(); break;
            }
        }
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void WindowClick(object sender, RoutedEventArgs e) => SelectSource(false);
    private void MonitorClick(object sender, RoutedEventArgs e) => SelectSource(true);
    private void ToggleClick(object sender, RoutedEventArgs e) => ToggleTranslation();
    private void ActionClick(object sender, RoutedEventArgs e) => Act();
    private void DistanceClick(object sender, RoutedEventArgs e) => MovePlayer();
    private void FullClick(object sender, RoutedEventArgs e) => ToggleFull();
}
