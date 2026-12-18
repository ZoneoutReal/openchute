using OpenChute.Core;
using System.Windows;

namespace OpenChute;

public partial class MainWindow
{
    private RealtimeDesktopSession? liveSession;
    private LocalVoiceSession? localVoice;
    private bool liveMuted;
    private bool capturePausedForReply;
    private bool resumeAfterReplyInterruption;
    private bool capturePausedForText;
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
            if (localVoice == local && !CaptureMuted)
                OnLiveSpeech();
        };
        local.RequestReady += request =>
        {
            if (localVoice == local && !CaptureMuted && voiceSession)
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
                SetPhase(liveMuted ? "Muted" : "Listening");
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
            if (liveSession != live || CaptureMuted)
                return;

            // The speech interrupt invalidates the current local generation before any new
            // model reply can authorize desktop work.
            OnLiveSpeech();
        });
        live.RequestReady += request => Dispatcher.InvokeAsync(() =>
        {
            if (liveSession == live && !CaptureMuted && voiceSession)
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
                SetPhase(liveMuted ? "Muted" : "Listening");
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

    private bool CaptureMuted => liveMuted || capturePausedForReply || capturePausedForText;

    private void ApplyCaptureMute()
    {
        liveSession?.SetMuted(CaptureMuted);
        localVoice?.SetMuted(CaptureMuted);
        UpdateMicrophoneControl();
    }

    private void SetLiveMute(bool muted)
    {
        liveMuted = muted;
        ApplyCaptureMute();
    }

    private async Task<bool> SpeakReplyAsync(string message, Operation operation)
    {
        // Prevent the assistant's own speaker output from becoming a new request.
        capturePausedForReply = true;
        ApplyCaptureMute();
        takeover.Stop();
        SetPhase("Speaking");
        try
        {
            await SpokenReply.SpeakAsync(message, operation.Token);
            return Gate.IsCurrent(operation.Turn);
        }
        catch (OperationCanceledException) when (!Gate.IsCurrent(operation.Turn))
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            if (!Gate.IsCurrent(operation.Turn))
                return false;
            // The requested work is complete even if the speaker is unavailable.
            conversation.UpdateReply(message, streaming: false);
            CheckTarget();
            Status("The speaker is unavailable. Read the reply on screen.");
            return true;
        }
        finally
        {
            // Release the microphone only after the audio device has actually stopped.
            // A canceled turn's generation may already be invalid, but playback still
            // owns this pause until its cleanup completes.
            capturePausedForReply = false;
            ApplyCaptureMute();
            if (resumeAfterReplyInterruption)
            {
                resumeAfterReplyInterruption = false;
                if (voiceSession && work is null && visiblePanel == Panel.None)
                {
                    SetPhase(liveMuted ? "Muted" : "Listening");
                    if (!liveMuted && !HasContinuousVoice)
                        await StartVoiceCaptureAsync();
                }
            }
        }
    }

    private bool InterruptSpokenReply()
    {
        if (!voiceSession || !capturePausedForReply || SessionState.Text != "Speaking")
            return false;

        resumeAfterReplyInterruption = true;
        CancelTurn(preserveVoice: true);
        monitoredTarget = TargetPicker.SelectedItem as DesktopWindow;
        monitoredBounds = monitoredTarget is { } target && target.TryGetBounds(out var bounds) ? bounds : null;
        SetPhase("Interrupting");
        Status("Speak when the microphone is listening again.");
        return true;
    }

    private void EndLiveSession()
    {
        var old = liveSession;
        var local = localVoice;
        liveSession = null;
        localVoice = null;
        liveMuted = false;
        resumeAfterReplyInterruption = false;
        capturePausedForText = false;
        UpdateMicrophoneControl();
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

    private async void ToggleMute_Click(object sender, RoutedEventArgs args)
    {
        if (requestingPermission)
            return;
        if (!voiceSession)
        {
            BeginVoiceSession();
            return;
        }

        bool muted = !liveMuted;
        if (visiblePanel == Panel.Text)
        {
            capturePausedForText = false;
            ShowPanel(Panel.None);
        }
        if (muted && !capturePausedForReply && (work is not null || review is not null || microphone is not null))
        {
            CancelTurn(preserveVoice: true);
            ShowPanel(Panel.None);
            monitoredTarget = TargetPicker.SelectedItem as DesktopWindow;
            monitoredBounds = monitoredTarget is { } target && target.TryGetBounds(out var bounds) ? bounds : null;
        }
        SetLiveMute(muted);
        RestoreTargetFocus();
        if (capturePausedForReply)
            return;

        if (SessionState.Text is "Connecting" or "Preparing voice")
            return;
        SetPhase(muted ? "Muted" : "Listening");
        if (!muted && !HasContinuousVoice)
            await StartVoiceCaptureAsync();
    }
}
