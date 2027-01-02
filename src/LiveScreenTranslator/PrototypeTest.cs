using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using LiveScreenTranslator.Scene;

namespace LiveScreenTranslator;

// Интеграционная проверка запускается явно в интерактивном сеансе Windows.
// В журнал выводятся только результаты проверок, без содержимого кадров.
internal static class PrototypeTest
{
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(long point);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint hwnd, uint message, nint key, nint data);

    internal static async Task RunAsync(MainWindow window, bool monitor)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        int exitCode = 1;
        try
        {
            window.Activate();
            await Task.Delay(250);
            if (monitor)
                window.SelectSource(true);
            output.WriteLine(monitor ? "Monitor capture" : "Scene window capture");
            await Expect(Cue.Open, "initial");
            VerifyInput();
            Press(Key.E);
            await Expect(Cue.Close, "open door");
            Press(Key.Space);
            await Expect(Cue.None, "walk away");
            Press(Key.Space);
            await Expect(Cue.Close, "return");
            ClickCaption();
            await Expect(Cue.Open, "close door");
            window.Left += 15;
            window.Width -= 64;
            await Expect(Cue.Open, "move and resize");
            VerifyInput();
            Press(Key.F11);
            await Expect(Cue.Open, "borderless");
            if (window.TitleBar.IsVisible)
                throw new InvalidOperationException("borderless");
            VerifyInput();
            Press(Key.E);
            await Expect(Cue.Close, "borderless action");
            Press(Key.Escape);
            await Expect(Cue.Close, "restore");
            if (!window.TitleBar.IsVisible)
                throw new InvalidOperationException("restore");
            window.ToggleTranslation();
            await Task.Delay(250);
            if (window.Translation.Running || window.Translation.HasGoal || window.Translation.Command != Cue.None)
                throw new InvalidOperationException("stop");
            window.ToggleTranslation();
            await Expect(Cue.Close, "restart");
            exitCode = 0;
            output.WriteLine("PASS");
        }
        catch (Exception ex)
        {
            output.WriteLine($"FAIL {ex.GetType().Name} {ex.Message} {window.NoticeText.Text}");
        }
        finally
        {
            Application.Current.Shutdown(exitCode);
        }

        void Press(Key key)
        {
            nint handle = Desktop.Handle(window);
            int vk = KeyInterop.VirtualKeyFromKey(key);
            PostMessage(handle, 0x0100, vk, 1); // WM_KEYDOWN
            PostMessage(handle, 0x0101, vk, unchecked((nint)0xC0000001L)); // WM_KEYUP
        }

        void ClickCaption()
        {
            VerifyInput();
            // Проверяем обработчик самой кнопки, не перемещая системный указатель.
            var peer = new ButtonAutomationPeer(window.Prompt);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
        }

        async Task Expect(Cue expected, string step)
        {
            await Task.Delay(180);
            long start = window.Translation.MatchedFrames;
            for (int i = 0; i < 80; i++)
            {
                var live = window.Translation;
                if (live.MatchedFrames >= start + 2 && live.HasGoal && live.Command == expected)
                {
                    AssertAligned();
                    output.WriteLine($"OK {step} {live.MatchedFrames}");
                    return;
                }
                if (!live.Running)
                    break;
                await Task.Delay(50);
            }
            throw new InvalidOperationException($"{step}, active={window.IsActive}, " +
                $"goal={window.Translation.HasGoal}, command={window.Translation.Command}, frames={window.Translation.MatchedFrames}");
        }

        void AssertAligned()
        {
            var layers = window.OwnedWindows.OfType<TranslationLayer>().Where(x => x.IsVisible).ToArray();
            int expected = window.Translation.Command == Cue.None ? 1 : 2;
            if (layers.Length != expected)
                throw new InvalidOperationException("visible layers");
            var slots = new[] { window.GoalSlot, window.ActionSlot };
            foreach (var slot in slots.Take(expected))
            {
                var box = Desktop.OnScreen(slot);
                if (!layers.Any(layer =>
                {
                    var r = Desktop.WindowBounds(Desktop.Handle(layer));
                    return Math.Abs(r.Left - box.X) <= 1 && Math.Abs(r.Top - box.Y) <= 1 &&
                           Math.Abs(r.Width - box.Width) <= 1 && Math.Abs(r.Height - box.Height) <= 1;
                }))
                    throw new InvalidOperationException("overlay position");
            }
        }

        void VerifyInput()
        {
            var box = Desktop.OnScreen(window.ActionSlot);
            uint x = (uint)(box.X + box.Width / 2);
            int y = box.Y + box.Height / 2;
            if (WindowFromPoint(((long)y << 32) | x) != Desktop.Handle(window))
                throw new InvalidOperationException("mouse input");
            output.WriteLine("OK click-through");
        }
    }
}
