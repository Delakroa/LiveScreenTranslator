using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LiveScreenTranslator.Cloud;

namespace LiveScreenTranslator.Reader;

internal partial class ReaderWindow : Window
{
    private const int StopKey = 101;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private ReadingSession? _session;
    private ChatGptAuth? _auth;
    private ChatGptClient? _chat;
    private string? _preferredModel;
    private int _waitMs = 3000;
    private bool _hybrid;
    private ReaderOverlay? _overlay;
    private Source? _target;
    private Reading? _result;
    private WindowFit? _fit;
    private long _nextAdviceCheck;
    private bool _exclusive, _frameMismatch;
    private bool _hotkey, _opening, _closed;
    private int _generation;
    private int _textSize = Math.Clamp((int)Math.Round(SystemParameters.PrimaryScreenHeight / 100) * 2, 16, 36);

    internal ReaderWindow()
    {
        InitializeComponent();
        SizeLabel.Text = "Авто";
        if (!LocalModel.Available)
        {
            Mode.Text = "Только распознавание  ·  Без модели";
            Mode.Foreground = Brushes.Wheat;
            Toggle.Content = "Распознать";
            ShowOverlay.IsChecked = false;
            ShowOverlay.IsEnabled = false;
            Glossary.IsChecked = false;
            Glossary.IsEnabled = false;
            Dialogues.IsChecked = false;
            Dialogues.IsEnabled = false;
        }
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(Desktop.Handle(this))?.AddHook(WindowMessage);
            Reload();
        };
        Activated += (_, _) => { if (_session is null && !_opening) Reload(); };
        _timer.Tick += (_, _) => Paint();
        Closing += (_, _) => { _closed = true; Stop(); _chat?.Dispose(); _auth?.Dispose(); };
    }

    private void Reload(Source? desired = null)
    {
        var list = Source.List();
        if (desired != null && desired.IsAlive)
        {
            list.RemoveAll(s => s.Handle == desired.Handle && s.ProcessId == desired.ProcessId);
            list.Insert(0, desired);
        }
        else if (Sources.SelectedItem is Source selected)
        {
            desired = list.Find(s => s.Handle == selected.Handle && s.ProcessId == selected.ProcessId);
        }
        Sources.ItemsSource = list;
        Sources.SelectedItem = desired;
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool running = _session != null;
        CloudButton.IsEnabled = !running && !_opening && LocalModel.Available;
        CloudButton.Opacity = CloudButton.IsEnabled ? 1 : .5;
        Quiet.IsEnabled = !running && !_opening;
        Refresh.IsEnabled = Sources.IsEnabled = TryPad.IsEnabled = !running && !_opening;
        Toggle.IsEnabled = !_opening && Sources.SelectedItem is Source;
        Toggle.Content = running ? "Остановить" : LocalModel.Available ? "Перевести на ПК" : "Распознать";
        Toggle.Opacity = Toggle.IsEnabled ? 1 : .55;
        if (!running && _auth?.IsSignedIn == true && Status.Text != "Захват завершён")
        {
            Hint.Text = "ChatGPT подключён. Захват выключен";
            Detail.Text = "Нажмите «Перевод с ChatGPT…», выберите окно и разрешите перевод.";
        }
    }

    private void SourceChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_session != null || _opening)
            return;
        Status.Text = Sources.SelectedItem is Source { IsMonitor: true }
            ? "После запуска будет виден весь монитор" : "Захват выключен";
        UpdateControls();
    }

    private void ToggleClick(object sender, RoutedEventArgs e)
    {
        if (_session != null)
            Stop();
        else if (Sources.SelectedItem is Source source)
            Start(source);
    }

    private void CloudClick(object sender, RoutedEventArgs e) => OpenCloud();

    internal void OpenCloud()
    {
        if (_session != null || _opening || !LocalModel.Available) return;
        _opening = true;
        UpdateControls();
        try
        {
            _auth ??= new ChatGptAuth();
            _chat ??= new ChatGptClient(_auth.AccessTokenAsync);
            var source = Sources.SelectedItem as Source;
            var dialog = new ChatGptWindow(_auth, _chat, source, _preferredModel, _waitMs) { Owner = this };
            bool? accepted = dialog.ShowDialog();
            _preferredModel = dialog.SelectedModel;
            _waitMs = dialog.WaitMs;
            if (accepted == true && dialog.Approved is { } model &&
                dialog.ApprovedWindow is { IsMonitor: false, IsAlive: true } approved && _auth.IsSignedIn)
            {
                Reload(approved);
                if (ReferenceEquals(Sources.SelectedItem, approved) && approved.HasSameCaption())
                    Start(approved, new CloudConsent(approved, _chat, model.Id, _waitMs));
                else Stop("Окно изменилось. Выберите его заново.");
            }
            else if (!_auth.IsSignedIn) Stop();
        }
        catch (Exception)
        {
            Status.Text = "Не удалось открыть настройки ChatGPT. Доступен перевод на ПК.";
        }
        finally
        {
            _opening = false;
            UpdateControls();
        }
    }

    private void Start(Source source, CloudConsent? cloud = null)
    {
        if (!source.IsAlive)
        {
            Stop("Источник уже закрыт. Обновите список окон.");
            return;
        }
        int id = ++_generation;
        try
        {
            _target = source;
            if (source.IsMonitor && !Desktop.SetWindowDisplayAffinity(Desktop.Handle(this), 0x11))
                throw new InvalidOperationException();
            _session = new ReadingSession(source, LocalModel.Available ? LocalModel.Location : null,
                reading => Dispatcher.BeginInvoke(() =>
                {
                    if (id == _generation)
                        ShowReading(reading);
                }),
                error => Dispatcher.BeginInvoke(() => { if (id == _generation) Stop(error); }),
                quiet: Quiet.IsChecked == true, glossary: Glossary.IsChecked == true,
                joinDialogues: Dialogues.IsChecked == true, cloud: cloud);
            if (cloud != null && !_session.HasCloud)
            {
                Stop("Окно изменилось. Выберите его заново.");
                return;
            }
            _hybrid = _session.HasCloud;
            if (_hybrid)
            {
                Mode.Text = "EN  →  RU    ·    ПК + ChatGPT";
                Mode.ToolTip = cloud!.Model;
            }
            _hotkey = RegisterHotKey(Desktop.Handle(this), StopKey, 0x4003, 'T');
            HotkeyText.Text = _hotkey ? "Ctrl + Alt + T   ·   Стоп" : "Остановка кнопкой";
            Status.Text = "Жду первый кадр…";
            Indicator.Fill = Brushes.Aquamarine;
            Hint.Text = "Ищу английский текст…";
            Detail.Text = "Если окно свёрнуто, разверните его.";
            ShowNarrator();
            UpdateControls();
            _timer.Start();
            if (!source.IsMonitor)
                Source.SetForegroundWindow(source.Handle);
        }
        catch (Exception)
        {
            Stop("Не удалось запустить захват выбранного источника.");
        }
    }

    private void ShowReading(Reading reading)
    {
        if (reading.PadStamp != 0 && (_target == null || WritingPad.Stamp(_target) != reading.PadStamp))
            return;
        SizeControls.Visibility = reading.PadStamp == 0 ? Visibility.Visible : Visibility.Collapsed;
        PadSize.Visibility = reading.PadStamp != 0 ? Visibility.Visible : Visibility.Collapsed;
        if (reading.CloudDisabled)
        {
            Mode.Text = "EN  →  RU    ·    ChatGPT отключён";
            Mode.ToolTip = null;
        }
        CloudNotice.Text = string.Join(Environment.NewLine,
            new[] { reading.CloudNotice, reading.LocalNotice }.Where(n => n != null));
        CloudNotice.Visibility = CloudNotice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool updateTable = _result == null || _result.Pending != reading.Pending ||
            !_result.Rows.SequenceEqual(reading.Rows);
        _result = reading;
        if (updateTable)
        {
            bool complete = !reading.Pending && LocalModel.Available;
            Rows.ItemsSource = reading.Rows.Select(line => new
            {
                line.Original,
                Badge = Badge(line, complete),
                Context = line.Speaker == null ? null : "Говорящий по подписи — " + line.Speaker +
                    (line.Gender switch { "m" => " · мужской род", "f" => " · женский род", _ => " · род неизвестен" }),
                Translation = line.Translation.Length > 0 ? line.Translation : reading.Pending ? "…" : "—"
            }).ToArray();
        }
        Blank.Visibility = reading.Lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Hint.Text = "Пока нет английских строк";
        Detail.Text = "Попробуйте набрать фразу или увеличить размер текста в окне.";
        if (reading.CapturePaused)
        {
            Hint.Text = "Жду восстановления изображения";
            Detail.Text = "Разверните окно или дождитесь первого кадра.";
        }
        else if (reading.PadState is WritingState.Cyrillic or WritingState.Typing or WritingState.Empty)
        {
            Hint.Text = reading.PadState switch
            {
                WritingState.Cyrillic => "В тексте есть кириллица",
                WritingState.Typing => "Жду окончания ввода…",
                _ => "Введите фразу на английском"
            };
            Detail.Text = "Переводим с английского на русский. Пока вы печатаете, оригинал остаётся на месте.";
        }
        int count = reading.Rows.Count(l => l.Translation.Length > 0);
        int remote = reading.Rows.Count(l => l.FromCloud);
        bool hybrid = _hybrid && !reading.CloudDisabled;
        string sources = hybrid ? $"   ·   ChatGPT {remote}" : "";
        Status.Text = reading.CapturePaused ? "Захват приостановлен" :
            reading.Pending ? (hybrid ? "Перевожу…" : "Перевожу на ПК…") :
            !LocalModel.Available ? $"Распознано строк: {reading.Lines.Length}" :
            reading.Lines.Length == 0 ? "Захват включён" :
            $"Переведено {count} из {reading.Rows.Length}{sources}   ·   {reading.ElapsedMs} мс";
        Status.ToolTip = reading.CapturePaused ? null :
            "Время обработки последнего изменившегося кадра без ожидания захвата и вывода.";
        Paint();
    }

    private static string Badge(Readout line, bool complete)
    {
        if (complete && line.Translation.Length == 0) return "оригинал";
        if (line.Speaker != null)
        {
            string who = line.Gender switch { "m" => "м. р.", "f" => "ж. р.", _ => "род ?" };
            return line.FromCloud ? "ChatGPT · " + who : who;
        }
        return line.FromCloud ? "ChatGPT" : line.FromGlossary ? "словарь" :
            line.IsPrompt ? "подсказка" : line.LineCount > 1 ? "реплика" : "";
    }

    private void TranslationOptionsClick(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        _session.SetOptions(Glossary.IsChecked == true, Dialogues.IsChecked == true);
        ShowNarrator();
    }

    private void ShowNarrator()
    {
        Narrator.Text = _session?.NarratorGender switch
        {
            "m" => "Без подписи · м. р.",
            "f" => "Без подписи · ж. р.",
            _ => ""
        };
        Narrator.Visibility = Glossary.IsChecked == true && Narrator.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SmallerClick(object sender, RoutedEventArgs e) => ChangeSize(-2);
    private void LargerClick(object sender, RoutedEventArgs e) => ChangeSize(2);
    private void AutoSizeClick(object sender, RoutedEventArgs e) => ChangeSize(0);

    private void ChangeSize(int delta)
    {
        if (delta != 0)
            AutoSize.IsChecked = false;
        _textSize = Math.Clamp(_textSize + delta, 12, 72);
        SizeLabel.Text = AutoSize.IsChecked == true ? "Авто" : _textSize.ToString();
        if (_session != null)
            Paint();
    }

    private void AdviceForWindow(Source target, Int32Rect area, bool canDisplay, bool mismatch)
    {
        long now = Environment.TickCount64;
        bool changed = mismatch != _frameMismatch;
        if (now < _nextAdviceCheck && !changed)
            return;
        _frameMismatch = mismatch;
        _nextAdviceCheck = now + 450;
        if (_fit is { StillApplied: false })
            _fit = null;
        if (canDisplay)
            _exclusive = Desktop.ExclusiveFullscreen();
        bool offerFit = _fit != null || WindowFit.CanFit(target);
        bool full = false;
        if (canDisplay)
        {
            var screen = Desktop.MonitorBounds(Desktop.Monitor(target.Handle));
            full = area.X == screen.Left && area.Y == screen.Top &&
                area.Width == screen.Width && area.Height == screen.Height;
        }
        string? note = mismatch ? "Размер кадра отличается от размера окна. Ожидаю подходящий кадр." :
            _fit != null ? "Картинка занимает весь экран. При остановке окно вернётся на место." :
            _exclusive ? "Windows сообщает об эксклюзивном режиме. Выберите оконный режим или режим без рамок в игре." :
            offerFit ? "Игра в окне. Можно сдвинуть рамку за края монитора без смены разрешения." :
            full ? "Если перевода не видно, переключите игру в оконный режим или режим без рамок. В некоторых играх работает Alt + Enter." :
            null;
        if (note == null && !canDisplay && !changed && FitButton.Visibility != Visibility.Visible)
            return;
        Advice.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
        AdviceText.Text = note ?? "";
        FitButton.Visibility = offerFit && !_exclusive ? Visibility.Visible : Visibility.Collapsed;
        FitButton.Content = _fit == null ? "На весь экран" : "Вернуть окно";
    }

    private void FitClick(object sender, RoutedEventArgs e)
    {
        if (_target is not { IsMonitor: false } target || !target.IsAlive)
            return;
        if (_fit != null)
        {
            _fit.Dispose();
            _fit = null;
        }
        else if ((_fit = WindowFit.TryFit(target)) == null)
        {
            Status.Text = "Окно не удалось выровнять. Проверьте разрешение и режим игры.";
            return;
        }
        _nextAdviceCheck = 0;
        Source.SetForegroundWindow(target.Handle);
        Paint();
    }

    private void Paint()
    {
        if (_target == null || !_target.IsAlive)
        {
            Stop("Источник закрыт или отключён.");
            return;
        }
        if (_result?.CapturePaused == true)
        {
            Advice.Visibility = Visibility.Collapsed;
            _nextAdviceCheck = 0;
            _overlay?.Hide();
            return;
        }
        bool canDisplay = _target.CanDisplay;
        var area = canDisplay ? _target.Area() : default;
        bool mismatch = canDisplay && _result != null && !ReaderOverlay.FitsFrame(area, _result.Width, _result.Height);
        if (!_target.IsMonitor)
            AdviceForWindow(_target, area, canDisplay, mismatch);
        if (ShowOverlay.IsChecked != true || !canDisplay || _result is null || mismatch ||
            _result.PadStamp != 0 && WritingPad.Stamp(_target) != _result.PadStamp)
        {
            _overlay?.Hide();
            return;
        }
        // Пока соседняя строка переводится, её место уже занято оригиналом.
        var lines = _result.Lines.AsEnumerable();
        nint foreground = Source.GetForegroundWindow();
        if (_target.IsMonitor && WindowState != WindowState.Minimized)
        {
            var box = Desktop.WindowBounds(Desktop.Handle(this));
            var front = Desktop.WindowBounds(foreground);
            if (IsActive || front.Left > box.Left || front.Top > box.Top ||
                front.Right < box.Right || front.Bottom < box.Bottom)
                lines = lines.Where(l => l.Bounds.X + area.X > box.Right ||
                    l.Bounds.X + l.Bounds.Width + area.X < box.Left ||
                    l.Bounds.Y + area.Y > box.Bottom || l.Bounds.Y + l.Bounds.Height + area.Y < box.Top);
        }
        if (_result.PadStamp != 0)
        {
            // Единая левая граница редактора. Длина перевода не сдвигает начало строки.
            int margin = Math.Max(1, WritingPad.HeaderPixels(_target) * 2 / 3);
            lines = lines.Select(line => line with { ColumnRight = area.Width - margin });
        }
        var visible = lines.ToArray();
        if (!visible.Any(l => l.Translation.Length > 0 || l.MaskOnly))
        {
            _overlay?.Hide();
            return;
        }
        try
        {
            _overlay ??= new ReaderOverlay();
            _overlay.Present(area, visible, _target.IsMonitor ? foreground : _target.Handle,
                _result.PadStamp != 0 ? WritingPad.TextSize : AutoSize.IsChecked == true ? 0 : _textSize);
        }
        catch (Exception)
        {
            ShowOverlay.IsChecked = false;
            _overlay?.Dispose();
            _overlay = null;
            Status.Text = "Слой недоступен. Перевод виден в таблице.";
        }
    }

    private void Stop(string? error = null)
    {
        ++_generation;
        _timer.Stop();
        if (_hotkey)
            UnregisterHotKey(Desktop.Handle(this), StopKey);
        _hotkey = false;
        _session?.Dispose();
        _session = null;
        ShowNarrator();
        _overlay?.Dispose();
        _overlay = null;
        _fit?.Dispose();
        _fit = null;
        _exclusive = false;
        _frameMismatch = false;
        _nextAdviceCheck = 0;
        Advice.Visibility = Visibility.Collapsed;
        CloudNotice.Visibility = Visibility.Collapsed;
        SizeControls.Visibility = Visibility.Visible;
        PadSize.Visibility = Visibility.Collapsed;
        if (_hybrid)
        {
            Mode.Text = "EN  →  RU    ·    На этом ПК";
            Mode.ToolTip = null;
            _hybrid = false;
        }
        if (_target is { IsMonitor: true })
            Desktop.SetWindowDisplayAffinity(Desktop.Handle(this), 0);
        _target = null;
        _result = null;
        Rows.ItemsSource = null;
        Blank.Visibility = Visibility.Visible;
        Hint.Text = "Захват остановлен";
        Detail.Text = error ?? "Выберите источник или проверьте перевод на своей фразе.";
        Indicator.Fill = error == null ? Brushes.LightSlateGray : Brushes.Wheat;
        HotkeyText.Text = "";
        Status.ToolTip = null;
        Status.Text = error == null ? "Захват выключен" : "Захват завершён";
        UpdateControls();
    }

    private static Process Launch(string mode) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, ArgumentList = { mode }
    }) ?? throw new InvalidOperationException();

    private async void PadClick(object sender, RoutedEventArgs e)
    {
        _opening = true;
        UpdateControls();
        try
        {
            using var pad = Launch("--pad");
            for (int i = 0; i < 100 && !pad.HasExited && pad.MainWindowHandle == 0; ++i)
            {
                await Task.Delay(60);
                if (_closed) return;
                pad.Refresh();
            }
            if (pad.HasExited || pad.MainWindowHandle == 0)
                throw new InvalidOperationException();
            var source = Source.Window(pad.MainWindowHandle, "Окно для своей фразы");
            if (source.ProcessId != pad.Id)
                throw new InvalidOperationException();
            var area = SystemParameters.WorkArea;
            if (WindowState == WindowState.Normal && area.Width >= ActualWidth + 650)
            {
                Left = area.Left + (area.Width - ActualWidth - 640) / 2;
                var point = PointToScreen(new Point(ActualWidth + 20, 0));
                var bounds = source.Area();
                Desktop.Position(source.Handle, new Int32Rect((int)point.X, (int)point.Y, bounds.Width, bounds.Height));
            }
            Reload(source);
            Start(source);
        }
        catch (Exception)
        {
            Stop("Не удалось открыть тестовое окно. Попробуйте выбрать Блокнот.");
        }
        finally
        {
            _opening = false;
            UpdateControls();
        }
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == StopKey && _hotkey)
        {
            Stop();
            handled = true;
        }
        return 0;
    }

    private void DoorClick(object sender, RoutedEventArgs e)
    {
        try { Launch("--door").Dispose(); }
        catch (Exception) { Status.Text = "Не удалось открыть демо."; }
    }

    private void RefreshClick(object sender, RoutedEventArgs e) => Reload();
    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
}
