using System.Windows;

namespace LiveScreenTranslator;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            MessageBox.Show("Нужна Windows 10 версии 2004 или новее.", "LiveScreenTranslator");
            return 1;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        if (args is ["--pad"])
            return app.Run(new Reader.WritingPad());
        if (args is not (["--door"] or ["--self-test"] or ["--self-test-monitor"]))
        {
            var reader = new Reader.ReaderWindow();
            if (args is ["--chatgpt"])
                reader.Loaded += (_, _) => reader.Dispatcher.BeginInvoke(reader.OpenCloud);
            return app.Run(reader);
        }
        var window = new MainWindow();
        app.MainWindow = window;
        if (args is ["--self-test"] or ["--self-test-monitor"])
        {
            window.ContentRendered += RunOnce;
            async void RunOnce(object? sender, EventArgs e)
            {
                window.ContentRendered -= RunOnce;
                await PrototypeTest.RunAsync(window, args[0] == "--self-test-monitor");
            }
        }

        return app.Run(window);
    }
}
