using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using OpenChute.Core;

namespace OpenChute;

public partial class MainWindow
{
    private bool workingOnAccount;
    private bool microphonePermission;
    private ChatGptSignIn? signIn;
    private Task<ChatGptSession>? refreshing;

    private ChatGptSignIn ChatGpt => signIn ??= new(http, settings.HostId);

    private void UpdateConnections()
    {
        if (!IsLoaded)
            return;

        ProviderStatus.Text = SelectedConnection switch
        {
            Connection.Demo => "Offline demo",
            Connection.ApiKey => "Using OpenAI API key",
            _ => "Using ChatGPT plan"
        };
        if (settings.Key is not null)
            ProviderStatus.Text += SelectedConnection == Connection.Demo ? " · Voice uses OpenAI" : "";
        AccountStatus.Text = settings.Session switch
        {
            { AccessToken.Length: > 0, CanUsePlan: true } profile =>
                $"ChatGPT connected{(profile.Email.Length > 0 ? $" as {profile.Email}" : "")}.",
            { AccessToken.Length: > 0 } => "Connected. ChatGPT plan permission was not granted.",
            _ => "ChatGPT is disconnected."
        };
        if (settings.Key is not null)
            AccountStatus.Text += " An API key is saved for OpenAI requests and voice.";
    }

    private bool SaveSettings(LocalSettings next)
    {
        try
        {
            SettingsStore.Save(next);
            settings = next;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Status("Windows could not update protected settings.");
            return false;
        }
    }

    private void SaveKey_Click(object sender, RoutedEventArgs args)
    {
        string key = ApiKeyInput.Password.Trim();
        if (key.Length == 0)
        {
            Status("Enter your OpenAI API key.");
            return;
        }
        if (key.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            Status("Remove spaces and line breaks from the API key.");
            return;
        }

        CancelTurn();
        if (SaveSettings(settings with { Key = key }))
        {
            ApiKeyInput.Clear();
            session.Select(TargetPicker.SelectedItem as DesktopWindow, connectionChanged: true);
            microphonePermission = false;
            sharing = null;
            Status("OpenAI API key saved.");
        }
        UpdateConnections();
    }

    private void ClearKey_Click(object sender, RoutedEventArgs args)
    {
        CancelTurn();
        if (SaveSettings(settings with { Key = null }))
        {
            ApiKeyInput.Clear();
            session.Select(TargetPicker.SelectedItem as DesktopWindow, connectionChanged: true);
            microphonePermission = false;
            sharing = null;
            Status("OpenAI API key cleared.");
        }
        UpdateConnections();
    }

    private async void Connect_Click(object sender, RoutedEventArgs args)
    {
        if (workingOnAccount || refreshing is { IsCompleted: false })
        {
            Status("Wait for the current ChatGPT connection to finish.");
            return;
        }

        var operation = StartOperation(180);
        workingOnAccount = true;
        try
        {
            Status("Complete sign-in in your browser. Choose Stop to cancel.");
            var profile = await ChatGpt.SignInAsync(url =>
                Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }),
                settings.Session, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (!Gate.IsCurrent(operation.Turn))
                return;
            if (!SaveSettings(settings with { Session = profile }))
                return;
            session.Select(TargetPicker.SelectedItem as DesktopWindow, connectionChanged: true);
            sharing = null;
            if (profile.CanUsePlan)
            {
                await LoadChatGptModelsAsync(profile, operation.Token);
                if (Gate.IsCurrent(operation.Turn))
                    Status("ChatGPT connected. Choose ChatGPT plan to use it.");
            }
            else
                Status("ChatGPT connected. Sign in again and allow ChatGPT plan usage to send requests.");
        }
        catch (Exception error)
        {
            ReportError(error, operation);
        }
        finally
        {
            workingOnAccount = false;
            UpdateConnections();
            FinishOperation(operation);
        }
    }

    private async void SignOut_Click(object sender, RoutedEventArgs args)
    {
        if (settings.Session is not { AccessToken.Length: > 0 } profile || workingOnAccount)
            return;

        var operation = StartOperation(12);
        workingOnAccount = true;
        session.Select(TargetPicker.SelectedItem as DesktopWindow, connectionChanged: true);
        sharing = null;
        try
        {
            bool revoked = false;
            try
            {
                if (refreshing is { IsCompleted: false } pending)
                    profile = await pending.WaitAsync(operation.Token);
                if (profile.RefreshToken.Length > 0)
                    revoked = await ChatGpt.RevokeAsync(profile, operation.Token);
            }
            catch (Exception)
            {
                // Local sign-out still applies if the provider cannot confirm revocation.
            }

            var disconnected = profile with
            {
                AccessToken = "", RefreshToken = "", IdToken = "", Scopes = "", ExpiresAt = DateTimeOffset.MinValue
            };
            if (!SaveSettings(settings with { Session = disconnected }))
            {
                settings = settings with { Session = disconnected };
                Status("Signed out in this session. Windows could not update the saved connection.");
                return;
            }

            ChatGptModels.ItemsSource = null;
            Status(revoked ? "Signed out of ChatGPT." :
                "Signed out locally. ChatGPT could not confirm remote sign-out. You can disconnect OpenChute in ChatGPT settings.");
        }
        finally
        {
            workingOnAccount = false;
            UpdateConnections();
            FinishOperation(operation);
        }
    }

    private async Task<IAssistant> ChatGptAssistantAsync(CancellationToken token)
    {
        var session = settings.Session ?? throw new ProviderException("Connect to ChatGPT first.");
        if (session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
        {
            if (refreshing is null || refreshing.IsCompleted)
            {
                refreshing = RefreshChatGptAsync(session);
                _ = refreshing.ContinueWith(finished => { _ = finished.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            session = await refreshing.WaitAsync(token);
        }

        if (!session.CanUsePlan)
            throw new ProviderException("Allow ChatGPT plan usage to send requests.");

        if (ChatGptModels.SelectedItem is not AvailableModel)
        {
            workingOnAccount = true;
            try { await LoadChatGptModelsAsync(session, token); }
            finally { workingOnAccount = false; }
        }

        var model = ChatGptModels.SelectedItem as AvailableModel ??
            throw new ProviderException("This ChatGPT account has no available models.");
        return new OpenAiAssistant(http, session.AccessToken, model.Slug);
    }

    private async Task<ChatGptSession> RefreshChatGptAsync(ChatGptSession session)
    {
        // Once sent, refresh can rotate the credential even if the user stops the model request.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var refreshed = await ChatGpt.RefreshAsync(session, timeout.Token);
        if (settings.Session != session)
            throw new OperationCanceledException();
        if (!SaveSettings(settings with { Session = refreshed }))
            throw new InvalidOperationException("Windows could not save the refreshed connection.");

        UpdateConnections();
        return refreshed;
    }

    private async Task LoadChatGptModelsAsync(ChatGptSession profile, CancellationToken token)
    {
        var models = await OpenAiAssistant.ListChatGptModelsAsync(http, profile.AccessToken, token);
        token.ThrowIfCancellationRequested();
        ChatGptModels.ItemsSource = models;
        ChatGptModels.SelectedItem = models.FirstOrDefault(model => model.Slug == OpenAiAssistant.DefaultModel)
            ?? models.FirstOrDefault();
    }

    private async void Voice_Click(object sender, RoutedEventArgs args)
    {
        if (microphone is not null)
            await FinishRecordingAsync(sendRequest: true);
        else
            StartRecording();
    }

    private void StartRecording()
    {
        if (workingOnAccount)
        {
            Status("Finish connecting your account or choose Stop.");
            return;
        }

        if (settings.Key is null)
        {
            Status("Voice needs a saved OpenAI API key. To use Windows dictation, focus Request and press Windows + H.");
            return;
        }

        if (TargetPicker.SelectedItem is not DesktopWindow target || !target.TryGetBounds(out var bounds))
        {
            Status("Select an open window before recording a request.");
            return;
        }

        CancelTurn();
        if (!microphonePermission)
        {
            microphonePermission = MessageBox.Show(this,
                "Allow OpenChute to send recordings to OpenAI using your saved API key? Choose Send voice to transcribe and submit a request for the selected window.",
                "Voice transcription", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                == MessageBoxResult.Yes;
            if (!microphonePermission)
            {
                Status("Microphone sharing was declined.");
                return;
            }
        }

        try
        {
            microphone = new Microphone();
            microphone.Start();
            monitoredTarget = target;
            monitoredBounds = bounds;
            microphoneTimer.Start();
            TalkButton.Content = "Send voice";
            AskButton.IsEnabled = false;
            SessionState.Text = "Listening";
            Status("Speak, then choose Send voice. Escape discards the recording.");
        }
        catch (Exception)
        {
            microphone?.Dispose();
            microphone = null;
            Status("The microphone is unavailable. Check Windows microphone access or type your request.");
        }
    }

    private async Task FinishRecordingAsync(bool sendRequest = false)
    {
        if (microphone is not { } recording)
            return;

        microphone = null;
        var target = monitoredTarget;
        var bounds = monitoredBounds;
        var operation = StartOperation(45);
        monitoredTarget = target;
        monitoredBounds = bounds;
        SessionState.Text = "Transcribing";
        bool submit = false;
        try
        {
            Status("Transcribing…");
            byte[] wave = await recording.StopAsync().WaitAsync(TimeSpan.FromSeconds(4), operation.Token);
            if (wave.Length == 0)
            {
                Status("No speech was detected. Choose Voice to try again.");
                return;
            }

            string transcript = await OpenAiAssistant.TranscribeAsync(http, settings.Key!, wave, operation.Token);
            if (!Gate.IsCurrent(operation.Turn))
                return;

            if (transcript.Length == 0)
            {
                Status("The transcription was empty. Try again or type your request.");
                return;
            }

            PromptBox.Text = transcript.Length > PromptBox.MaxLength ? transcript[..PromptBox.MaxLength] : transcript;
            PromptBox.Focus();
            submit = sendRequest && transcript.Length <= PromptBox.MaxLength;
            if (!submit)
                Status("Review the transcript, then choose Send.");
        }
        catch (Exception error)
        {
            ReportError(error, operation);
        }
        finally
        {
            recording.Dispose();
            if (Gate.IsCurrent(operation.Turn))
            {
                monitoredTarget = null;
                monitoredBounds = null;
            }
            FinishOperation(operation);
        }

        if (submit)
            await AskAsync();
    }

    private static async Task DiscardRecordingAsync(Microphone recording)
    {
        try { await recording.StopAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (Exception) { }
        finally { recording.Dispose(); }
    }
}
