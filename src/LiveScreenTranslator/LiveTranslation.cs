using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LiveScreenTranslator.Capture;
using LiveScreenTranslator.Scene;

namespace LiveScreenTranslator;

// Координаты и эталоны неизменяемы, пока рабочий поток анализирует один кадр.
// Ни состояние двери, ни ввод пользователя сюда не передаются.
internal sealed class LiveTranslation : IDisposable
{
    private sealed record Layout(Desktop.Bounds Frame, Int32Rect Goal, Int32Rect Action, Captions Labels);
    private sealed record Reading(Layout Layout, bool FoundGoal, Cue Command);

    private readonly Window _owner;
    private readonly Image _goalSlot, _actionSlot;
    private readonly TranslationLayer _goal, _action;
    private readonly Action<string?> _failed;
    private readonly Action<bool, Cue> _status;
    private readonly DispatcherTimer _watchdog;
    private readonly nint _handle;
    private ScreenCapture? _capture;
    private Layout? _layout;
    private Reading? _pending;
    private long _lastMatch;
    private int _generation;
    private int _queued;
    private bool _monitor;
    private nint _source;

    internal bool Running => _capture is not null;
    internal bool HasGoal => _goal.IsVisible;
    internal Cue Command { get; private set; }
    internal long MatchedFrames { get; private set; }

    internal LiveTranslation(Window owner, Image goalSlot, Image actionSlot,
        Action<bool, Cue> status, Action<string?> failed)
    {
        _owner = owner;
        _handle = Desktop.Handle(owner);
        _goalSlot = goalSlot;
        _actionSlot = actionSlot;
        _goal = new(owner);
        _action = new(owner);
        _status = status;
        _failed = failed;
        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _watchdog.Tick += (_, _) =>
        {
            if (_layout is not null && Environment.TickCount64 - _lastMatch > 3500)
                Fail("Исходные надписи не видны. Проверьте окно и запустите перевод снова.");
        };
    }

    internal void Start(bool monitor, Captions labels)
    {
        Stop();
        _monitor = monitor;
        if (monitor && (!_goal.ExclusionRequested || !_action.ExclusionRequested))
        {
            Fail("Windows не исключила перевод из захвата. Попробуйте «Окно сцены».");
            return;
        }

        int session = _generation;
        _source = monitor ? Desktop.Monitor(_handle) : _handle;
        _lastMatch = Environment.TickCount64;
        _capture = new ScreenCapture(_source, monitor,
            (buffer, w, h, stride) => Analyze(session, buffer, w, h, stride),
            message => _owner.Dispatcher.BeginInvoke(() =>
            {
                if (session == _generation)
                    Fail(message);
            }));
        UpdateGeometry(labels);
        _watchdog.Start();
    }

    internal void UpdateGeometry(Captions labels)
    {
        if (!Running)
            return;
        if (_owner.WindowState == WindowState.Minimized || !_owner.IsVisible || !_owner.IsActive)
        {
            Volatile.Write(ref _layout, null);
            Clear();
            return;
        }
        if (_monitor && Desktop.Monitor(_handle) != _source)
        {
            Fail("Окно перемещено на другой монитор. Выберите источник заново.");
            return;
        }
        var bounds = _monitor ? Desktop.MonitorBounds(_source) : Desktop.WindowBounds(_handle);
        var next = new Layout(bounds, Desktop.OnScreen(_goalSlot), Desktop.OnScreen(_actionSlot), labels);
        if (next == _layout)
            return;
        Volatile.Write(ref _layout, next);
        _lastMatch = Environment.TickCount64;
        Clear();
    }

    private void Analyze(int session, byte[] buffer, int width, int height, int stride)
    {
        var layout = Volatile.Read(ref _layout);
        if (layout is null || session != Volatile.Read(ref _generation))
            return;

        if (Math.Abs(layout.Frame.Width - width) > 2 || Math.Abs(layout.Frame.Height - height) > 2)
            return;

        // В оригинале метка золотистая. На слое перевода она мятная.
        int markX = layout.Goal.X - layout.Frame.Left + (int)Math.Round(layout.Goal.Width * (174d / 180));
        int markY = layout.Goal.Y - layout.Frame.Top + layout.Goal.Height / 2;
        if (markX < 0 || markX >= width || markY < 0 || markY >= height)
            return;
        int sample = markY * stride + markX * 4;
        bool original = buffer[sample + 2] - buffer[sample] > 45;
        bool goal = original && layout.Labels[Cue.Goal].Mask.Difference(buffer, width, height, stride,
            layout.Goal.X - layout.Frame.Left, layout.Goal.Y - layout.Frame.Top) < Captions.MaxDifference;
        Cue command = layout.Labels.DetectCommand(buffer, width, height, stride,
            layout.Action.X - layout.Frame.Left, layout.Action.Y - layout.Frame.Top);

        // Не ставим в очередь окна кадры или цепочку запоздалых результатов.
        Interlocked.Exchange(ref _pending, new Reading(layout, goal, command));
        if (Interlocked.Exchange(ref _queued, 1) == 0)
            _owner.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyLatest));
    }

    private void ApplyLatest()
    {
        Interlocked.Exchange(ref _queued, 0);
        var reading = Interlocked.Exchange(ref _pending, null);
        if (reading is null || !ReferenceEquals(reading.Layout, _layout))
            return;

        var layout = reading.Layout;
        if (!reading.FoundGoal)
        {
            Clear();
            _status(false, Cue.None);
            return;
        }

        _lastMatch = Environment.TickCount64;
        MatchedFrames++;
        Command = reading.Command;
        _goal.Present(layout.Labels[Cue.Goal].Russian, layout.Goal);
        if (Command == Cue.None)
            _action.Hide();
        else
            _action.Present(layout.Labels[Command].Russian, layout.Action);
        _status(true, Command);
    }

    private void Clear()
    {
        _goal.Hide();
        _action.Hide();
        Command = Cue.None;
    }

    private void Fail(string message)
    {
        Stop();
        _failed(message);
    }

    internal void Stop()
    {
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _layout, null);
        _watchdog.Stop();
        _capture?.Dispose();
        _capture = null;
        Clear();
    }

    public void Dispose()
    {
        Stop();
        _goal.Close();
        _action.Close();
    }
}
