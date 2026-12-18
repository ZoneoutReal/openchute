using OpenChute.Core;
using System.Windows;

namespace OpenChute;

public partial class MainWindow
{
    private RealtimeDesktopSession? liveSession;
    private LocalVoiceSession? localVoice;
    private bool liveMuted;
    private bool HasContinuousVoice => liveSession is not null || localVoice is not null;

    private async Task StartLocalVoiceAsync(DesktopWindow target)
    {
        var local = new LocalVoiceSession();
        localVoice = local;
        liveMuted = false;
        monitoredTarget = target;
        monitoredBounds = target.TryGetBounds(out var initial) ? initial : null;
        local.SpeechStarted += () =>
        {
            if (localVoice == local && !liveMuted)
                OnLiveSpeech();
        };
        local.RequestReady += request =>
        {
            if (localVoice == local && !liveMuted && voiceSession)
                _ = AskAsync(fromVoice: true, spoken: request);
        };
        local.Failed += message => Dispatcher.InvokeAsync(() =>
        {
            if (localVoice != local)
                return;
            CancelTurn();
            SetPhase("Paused");
            Notice(message);
        });

        SetPhase("Preparing voice");
        try
        {
            await local.StartAsync(target);
            if (localVoice == local && voiceSession)
                SetPhase("Listening");
        }
        catch (Exception error)
        {
            if (localVoice == local)
            {
                CancelTurn();
                SetPhase("Paused");
                Notice(error is InvalidOperationException ? error.Message :
                    "Local voice could not start. Check the speech model and Windows runtime in Settings.");
            }
        }
    }

    private void OnLiveSpeech()
    {
        if (work is not null || review is not null)
            CancelTurn(preserveVoice: true);
        monitoredTarget = TargetPicker.SelectedItem as DesktopWindow;
        if (monitoredTarget is not null && monitoredTarget.TryGetBounds(out var current))
            monitoredBounds = current;
        SetPhase("Listening");
    }

    private CapturedWindow? LatestFrame(DesktopWindow target, PixelBounds bounds) =>
        liveSession?.Latest(target, bounds) ?? localVoice?.Latest(target, bounds);

    private async Task StartLiveSessionAsync(DesktopWindow target)
    {
        if (!target.TryGetBounds(out var bounds))
            return;

        var live = new RealtimeDesktopSession();
        liveSession = live;
        liveMuted = false;
        monitoredTarget = target;
        monitoredBounds = bounds;
        SetPhase("Connecting");
        live.SpeechStarted += () => Dispatcher.InvokeAsync(() =>
        {
            if (liveSession != live || liveMuted)
                return;

            // The speech interrupt invalidates the current local generation before any new
            // model reply can authorize desktop work.
            OnLiveSpeech();
        });
        live.RequestReady += request => Dispatcher.InvokeAsync(() =>
        {
            if (liveSession == live && !liveMuted && voiceSession)
                _ = AskAsync(fromVoice: true, spoken: request);
        });
        live.Failed += message => Dispatcher.InvokeAsync(() =>
        {
            if (liveSession != live)
                return;
            CancelTurn();
            SetPhase("Paused");
            Notice(message);
        });

        try
        {
            await live.StartAsync(settings.Key!, Preferences.CustomInstructions, target);
            if (liveSession == live && voiceSession)
                SetPhase("Listening");
        }
        catch (Exception)
        {
            if (liveSession == live)
            {
                CancelTurn();
                SetPhase("Paused");
                Notice("Realtime could not connect. Check your API model access or select standard voice in Settings.");
            }
        }
    }

    private void SetLiveMute(bool muted)
    {
        liveMuted = muted;
        liveSession?.SetMuted(muted);
        localVoice?.SetMuted(muted);
    }

    private void EndLiveSession()
    {
        var old = liveSession;
        var local = localVoice;
        liveSession = null;
        localVoice = null;
        liveMuted = false;
        if (old is not null)
            _ = old.DisposeAsync().AsTask().ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        if (local is not null)
            _ = local.DisposeAsync().AsTask().ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }

    private void RefreshLiveFrames(DesktopWindow window)
    {
        liveSession?.SetTarget(window);
        localVoice?.SetTarget(window);
    }

    private void ToggleMute_Click(object sender, RoutedEventArgs args)
    {
        if (HasContinuousVoice)
        {
            if (!liveMuted && work is not null)
                CancelTurn(preserveVoice: true);
            SetLiveMute(!liveMuted);
            SetPhase(liveMuted ? "Muted" : "Listening");
        }
        else if (voiceSession)
            Stop_Click(sender, args);
        else
            BeginVoiceSession();
    }
}
