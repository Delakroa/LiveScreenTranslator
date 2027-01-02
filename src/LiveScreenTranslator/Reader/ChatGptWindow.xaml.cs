using System.Diagnostics;
using System.Windows;
using LiveScreenTranslator.Cloud;

namespace LiveScreenTranslator.Reader;

internal partial class ChatGptWindow : Window
{
    private const string Sample = "Mira took a deep breath and drew her sword.";
    private readonly ChatGptAuth _auth;
    private readonly ChatGptClient _client;
    private readonly CancellationTokenSource _stop = new();
    private bool _busy, _closing;

    internal CloudModel? Approved { get; private set; }
    internal Source? ApprovedWindow { get; private set; }
    internal int WaitMs => Deadline.SelectedIndex switch { 0 => 1000, 2 => 8000, _ => 3000 };
    internal string? SelectedModel => (Models.SelectedItem as CloudModel)?.Id;

    internal ChatGptWindow(ChatGptAuth auth, ChatGptClient client, Source? source, string? preferred, int waitMs)
    {
        InitializeComponent();
        _auth = auth;
        _client = client;
        Example.Text = Sample;
        Deadline.SelectedIndex = waitMs switch { 1000 => 0, 8000 => 2, _ => 1 };
        LoadTargets(source);
        Feedback.Text = "Вход доступен в поддерживаемых странах OpenAI. Россия и Беларусь в список не входят.";
        ShowAccounts();
        SetControls();
        Closed += (_, _) => { _closing = true; _stop.Cancel(); _stop.Dispose(); };
        if (auth.IsSignedIn)
            Loaded += async (_, _) => await LoadModelsAsync(preferred);
    }

    private void ShowAccounts()
    {
        string[] labels = _auth.Accounts;
        int previous = Accounts.SelectedIndex;
        Accounts.ItemsSource = labels.Append("Новый аккаунт").ToArray();
        Accounts.SelectedIndex = _auth.ActiveIndex >= 0 ? _auth.ActiveIndex : Math.Clamp(previous, 0, labels.Length);
    }

    private void ManageClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://chatgpt.com/settings/usage") { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { Feedback.Text = "Откройте настройки использования в ChatGPT."; }
    }

    private void LoadTargets(Source? selected)
    {
        var windows = Source.List().Where(s => !s.IsMonitor).ToArray();
        Targets.ItemsSource = windows;
        // Не выбираем первое попавшееся окно даже при единственном варианте.
        Targets.SelectedItem = windows.FirstOrDefault(s => s == selected);
    }

    private void RefreshTargetsClick(object sender, RoutedEventArgs e)
    {
        LoadTargets(Targets.SelectedItem as Source);
        SetControls();
    }

    private void TargetChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => SetControls();

    private void SetControls()
    {
        bool connected = _auth.IsSignedIn;
        SignIn.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        SignOut.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        Accounts.IsEnabled = SignIn.IsEnabled = !_busy && !connected;
        SignOut.IsEnabled = Reload.IsEnabled = Models.IsEnabled = !_busy && connected;
        Test.IsEnabled = !_busy && connected && Models.SelectedItem is CloudModel;
        Targets.IsEnabled = RefreshTargets.IsEnabled = Deadline.IsEnabled = !_busy;
        var window = Targets.SelectedItem as Source;
        Targets.ToolTip = window?.Caption;
        bool valid = window?.HasSameCaption() == true;
        Privacy.Text = window == null
            ? "Выберите одно окно из списка. Вход и проверка примера не включают захват. Весь монитор переводится только на ПК."
            : !valid ? "Окно закрыто или переименовано. Нажмите «Обновить окна» и выберите источник заново."
            : "OpenAI получит реплики окна даже в фоне, включая имена и чат. Словарь может подсказать род рассказчика. Кадры остаются на ПК. Обнаружив смену заголовка, отключим отправку. Быстрые смены вкладок и одинаковые заголовки можно пропустить.";
        Allow.IsEnabled = Test.IsEnabled && valid;
        foreach (var button in new[] { SignIn, SignOut, Test, Reload, Allow, RefreshTargets })
            button.Opacity = button.IsEnabled ? 1 : .45;
    }

    private async Task RunAsync(string status, Func<CancellationToken, Task> action)
    {
        if (_busy || _closing) return;
        _busy = true;
        SetControls();
        Feedback.Text = status;
        Answer.Text = "";
        try { await action(_stop.Token); }
        catch (OperationCanceledException) { if (!_closing) Feedback.Text = "Запрос отменён или время ожидания вышло."; }
        catch (CloudException ex)
        {
            if (!_closing)
            {
                if (ex.Kind is CloudFailure.Quota or CloudFailure.Region or CloudFailure.SignIn)
                    Models.ItemsSource = null;
                Feedback.Text = ex.Kind == CloudFailure.SignIn && _auth.IsSignedIn
                    ? "Нажмите «Выйти», затем войдите снова с разрешением на использование тарифа." : ex.Message;
            }
        }
        catch (Exception) { if (!_closing) Feedback.Text = "Ошибка подключения к ChatGPT. Проверьте сеть и повторите вход."; }
        finally
        {
            _busy = false;
            if (!_closing)
            {
                if (!_auth.IsSignedIn) Models.ItemsSource = null;
                ShowAccounts();
                SetControls();
            }
        }
    }

    private async void SignInClick(object sender, RoutedEventArgs e)
    {
        int index = Accounts.SelectedIndex;
        await RunAsync("Завершите вход в браузере. Чтобы отменить вход, закройте эту панель.", async token =>
        {
            await _auth.SignInAsync(index < _auth.Accounts.Length ? index : -1, token);
            token.ThrowIfCancellationRequested();
            if (_auth.FirstPlanUse)
                MessageBox.Show(this, "Запросы на перевод будут расходовать ваш тариф ChatGPT. Нажмите «Лимиты ChatGPT», чтобы проверить расход и настроить ограничения. Перевод окна включается отдельно.",
                    "Использование тарифа ChatGPT", MessageBoxButton.OK, MessageBoxImage.Information);
            await FetchAsync(null, token);
        });
    }

    private async Task FetchAsync(string? preferred, CancellationToken token)
    {
        Feedback.Text = "Получаю доступные модели…";
        Models.ItemsSource = null;
        var models = await _client.ModelsAsync(token);
        token.ThrowIfCancellationRequested();
        Models.ItemsSource = models;
        Models.SelectedItem = models.FirstOrDefault(m => m.Id == preferred)
            ?? models.FirstOrDefault(m => m.Id == "gpt-6-luna") ?? models.FirstOrDefault();
        Feedback.Text = models.Length == 0 ? "Для этого аккаунта нет доступных моделей."
            : "Захват выключен. Для перевода выберите окно внизу и нажмите «Разрешить и начать перевод».";
    }

    private Task LoadModelsAsync(string? preferred) =>
        RunAsync("Получаю доступные модели…", token => FetchAsync(preferred, token));

    private async void ReloadClick(object sender, RoutedEventArgs e) =>
        await LoadModelsAsync((Models.SelectedItem as CloudModel)?.Id);

    private async void SignOutClick(object sender, RoutedEventArgs e) =>
        await RunAsync("Завершаю сеанс…", async token =>
        {
            bool revoked = await _auth.SignOutAsync();
            token.ThrowIfCancellationRequested();
            Feedback.Text = revoked ? "Вы вышли из ChatGPT."
                : "Выполнен выход на ПК. Сервер не подтвердил отзыв доступа. Отключите приложение в настройках ChatGPT.";
        });

    private void ModelChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Allow == null) return;
        Answer.Text = "";
        SetControls();
    }

    private async void TestClick(object sender, RoutedEventArgs e)
    {
        if (Models.SelectedItem is not CloudModel model) return;
        await RunAsync("Перевожу пример…", async token =>
        {
            long start = Stopwatch.GetTimestamp();
            string result = await _client.TranslateAsync(model.Id, Sample, token);
            token.ThrowIfCancellationRequested();
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Answer.Text = ReadingSession.CheckTranslation(Sample, result);
            Feedback.Text = Answer.Text.Length == 0 ? "Ответ не прошёл проверку перевода."
                : $"{model.Name} · полный ответ за {ms:F0} мс. Захват экрана выключен.";
        });
    }

    private void AllowClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_auth.IsSignedIn || Models.SelectedItem is not CloudModel model) return;
        if (Targets.SelectedItem is not Source { IsMonitor: false } window || !window.HasSameCaption())
        {
            SetControls();
            return;
        }
        ApprovedWindow = window;
        Approved = model;
        DialogResult = true;
    }
}
