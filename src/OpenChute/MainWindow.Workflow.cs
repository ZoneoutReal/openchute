using System.Windows;
using System.Windows.Media.Imaging;
using OpenChute.Core;

namespace OpenChute;

public partial class MainWindow
{
    private const int MaximumSteps = 64;

    private bool EnsureSessionConsent(DesktopWindow target, bool voice)
    {
        bool connected = SelectedConnection != Connection.Demo;
        bool multiple = connected && Preferences.MultipleApps;
        bool shareWindow = connected && (multiple
            ? !session.DesktopAuthorized || !session.Permits(target)
            : sharing != (target, SelectedConnection));
        bool shareVoice = voice && !microphonePermission;
        if (!shareWindow && !shareVoice)
            return true;

        SetPhase("Permission");
        string destination = SelectedConnection == Connection.ChatGpt ? "your ChatGPT plan" : "your OpenAI API account";
        var description = new List<string>();
        if (shareVoice)
            description.Add(SelectedConnection != Connection.ApiKey
                ? "While listening, speech is transcribed on this computer. First use downloads a 142 MB speech model; your recordings stay local."
                : Preferences.RealtimeVoice
                    ? "While listening, microphone audio streams to OpenAI using your saved API key."
                    : "While listening, a completed spoken request is sent for transcription using your saved API key.");
        if (shareWindow)
        {
            description.Add(multiple
                ? $"OpenChute may switch among currently open apps and send the active authorized app's image and visible control labels to {destination}. Newly opened apps require review."
                : $"OpenChute may share images and controls from “{target.Title}” with {destination}.");
            if (Preferences.AutomaticActions)
                description.Add("Routine navigation and local draft edits may run automatically. Other actions require review.");
        }
        description.Add("Click the icon or use the session shortcut to interrupt a spoken reply or stop an active session. Press Escape twice to stop.");

        if (!RequestPermission(string.Join("\n\n", description), voice ? "Start voice session" : "Share desktop session"))
            return false;

        if (shareVoice)
            microphonePermission = true;
        if (shareWindow)
        {
            if (multiple)
                session.BeginDesktopScope(DesktopWindow.Enumerate());
            sharing = (target, SelectedConnection);
        }
        return true;
    }

    private async Task AskAsync(bool fromVoice = false, string? spoken = null)
    {
        if (workingOnAccount)
        {
            Notice("Finish connecting your account or choose Stop.");
            return;
        }

        string prompt = spoken ?? PromptBox.Text;
        if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > 4000)
        {
            Notice("Say or type a request of up to 4,000 characters.");
            return;
        }

        if (TargetPicker.SelectedItem is not DesktopWindow target)
        {
            Notice("Choose a window in Settings first.");
            return;
        }

        var connection = SelectedConnection;
        if ((connection == Connection.ApiKey && settings.Key is null) ||
            (connection == Connection.ChatGpt && settings.Session is not { CanUsePlan: true }))
        {
            CancelTurn();
            SetPhase("Setup");
            Notice("Connect a model in Settings.");
            return;
        }

        bool preserveVoice = voiceSession && (fromVoice || HasContinuousVoice);
        var operation = StartOperation(480, preserveVoice);
        ShowPanel(Panel.None);
        monitoredTarget = target;
        SetPhase("Thinking");
        bool completed = false;
        string? spokenReply = null;
        try
        {
            if (!EnsureSessionConsent(target, voice: false))
            {
                Notice("Window sharing was declined.");
                SetPhase("Paused");
                return;
            }

            bool workflow = connection != Connection.Demo;
            IAssistant assistant = connection switch
            {
                Connection.Demo => new OfflineAssistant(),
                Connection.ApiKey => new OpenAiAssistant(http, settings.Key!, ApiModelInput.Text.Trim()),
                _ => await ChatGptAssistantAsync(operation.Token)
            };

            if (PromptBox.Text == prompt)
                PromptBox.Clear();

            if (workflow)
                takeover.Start();
            var steps = new List<StepResult>();
            PriorWindowObservation? priorWindow = null;
            PriorWindowObservation? lastObservation = null;
            nint lastSurface = 0;
            bool officeFocusEstablished = false;
            uint? copiedClipboardSequence = null;
            int staleRetries = 0;
            int proposalRetries = 0;
            string? proposalFeedback = null;
            for (int index = 0; index < MaximumSteps; index++)
            {
                operation.Token.ThrowIfCancellationRequested();
                var owner = (TargetPicker.SelectedItem as DesktopWindow) ?? target;
                if (!owner.TryGetBounds(out var ownerBounds) || !Native.IsExpectedForeground(owner))
                    throw new InvalidOperationException("Focus an authorized window and try again.");
                target = Native.ActiveSurface(owner);
                if (!target.TryGetBounds(out var bounds))
                    throw new InvalidOperationException("The current app surface is no longer visible.");
                monitoredTarget = owner;
                monitoredBounds = ownerBounds;
                visualSurface = target;
                visualSurfaceBounds = bounds;
                string rawTitle = Native.Title(target.Handle);
                string title = target.Handle == owner.Handle ? rawTitle :
                    owner.Title + " · " + (rawTitle.Length > 0 ? rawTitle : Native.WindowClass(target.Handle));
                SetPhase("Thinking");

                WindowObservation observation;
                try
                {
                    observation = await WindowObservation.ReadAsync(target, bounds, workflow, operation.Token,
                        steps.Count == 0 && target.Handle == owner.Handle ? LatestFrame(target, bounds) : null);
                }
                catch (Exception error) when (error is not OperationCanceledException &&
                    Gate.IsCurrent(operation.Turn) && Native.IsExpectedForeground(owner) &&
                    !SameWindow(owner, target, bounds, rawTitle))
                {
                    // Native wizards can appear asynchronously after an action. Discard
                    // the observation of the previous surface and inspect the new one.
                    continue;
                }
                if (!Gate.IsCurrent(operation.Turn))
                    return;
                if (!SameWindow(owner, target, bounds, rawTitle))
                    continue;

                var choices = session.DesktopAuthorized ? session.Choices()
                    : new Dictionary<string, DesktopWindow>();
                string? image = observation.Frame?.Encode();
                var controls = observation.Controls.Select(item => item.Control).ToArray();
                if (lastSurface != 0 && lastSurface != target.Handle)
                {
                    priorWindow = lastObservation;
                    officeFocusEstablished = false;
                }
                lastSurface = target.Handle;
                lastObservation = new(title, controls, image);
                var turn = new TurnRequest(prompt, AssistantMode.Assist, image,
                    controls, session.PreviousTurn,
                    workflow, steps.ToArray(), choices.Select(pair => new WindowChoice(pair.Key, pair.Value.Title, pair.Value.ProcessName)).ToArray(),
                    session.DesktopAuthorized ? DesktopApps.Choices() : [], CombinedHistory(owner),
                    Preferences.CustomInstructions, title, Preferences.ReasoningEffort, priorWindow, proposalFeedback);

                Status("Observing the current window.");
                void OnAnswerText(string text)
                {
                    if (!Gate.IsCurrent(operation.Turn) || !SameWindow(owner, target, bounds, rawTitle))
                        return;
                    if (!fromVoice)
                    {
                        conversation.UpdateReply(text, streaming: true);
                        SetPhase("Replying");
                        CheckTarget();
                    }
                }

                Proposal proposal;
                try
                {
                    proposal = (assistant is OpenAiAssistant cloud
                        ? await cloud.ProposeAsync(turn, operation.Token, OnAnswerText)
                        : await assistant.ProposeAsync(turn, operation.Token)).Validate(turn);
                }
                catch (Exception error) when (workflow && Gate.IsCurrent(operation.Turn) &&
                    !operation.Token.IsCancellationRequested && ProposalRetry.For(error, proposalRetries) is { })
                {
                    var retry = ProposalRetry.For(error, proposalRetries)!;
                    proposalRetries++;
                    proposalFeedback = retry.Feedback;
                    conversation.Clear();
                    SetPhase("Retrying");
                    Status("Waiting for a fresh model response.");
                    await Task.Delay(retry.Delay, operation.Token);
                    continue;
                }
                proposalRetries = 0;
                proposalFeedback = null;
                if (!Gate.IsCurrent(operation.Turn))
                    return;
                if (!SameWindow(owner, target, bounds, rawTitle))
                {
                    conversation.Clear();
                    continue;
                }

                if (observation.Frame is { } frame)
                {
                    SnapshotImage.Source = frame.Image;
                    SnapshotPanel.Visibility = Visibility.Visible;
                }

                var control = observation.Controls.SingleOrDefault(item => item.Control.Id == proposal.ControlId);
                Present(proposal, control, showAnswer: !fromVoice);
                if (!proposal.IsAction)
                {
                    if (proposal.ContinueWorkflow == true && (proposal.Kind is "point" or "annotate" or "clear_annotations"))
                    {
                        steps.Add(new(index + 1, proposal.Kind, title, "Displayed guidance on the work surface. No desktop action was sent."));
                        continue;
                    }

                    RememberExchange(owner, prompt, proposal.Message);
                    spokenReply = proposal.Message;
                    SetPhase("Done");
                    completed = true;
                    break;
                }

                string label = control?.Control.Name
                    ?? (proposal.Rectangle is { } rectangle ? DesktopInput.LabelAt(target, bounds, rectangle) : "");
                if (WindowAutomation.IsRestricted(target))
                    throw new InvalidOperationException("This window is available for guidance only.");

                var approval = ActionApproval.Classify(proposal, label, workflow && Preferences.AutomaticActions,
                    owner.ProcessName.Equals("soffice.bin", StringComparison.OrdinalIgnoreCase));
                if (approval == ApprovalRequirement.Blocked)
                    throw new InvalidOperationException(proposal.Kind == "keypress" &&
                        string.Equals(proposal.Text, "Ctrl+X", StringComparison.OrdinalIgnoreCase)
                        ? "Cut is available in supported local document editors."
                        : "The selected control contains sensitive credentials.");

                string stepTarget = DescribeStep(proposal, label, choices, title);
                bool copy = proposal.Kind == "keypress" && string.Equals(proposal.Text, "Ctrl+C", StringComparison.OrdinalIgnoreCase);
                bool paste = proposal.Kind == "keypress" && string.Equals(proposal.Text, "Ctrl+V", StringComparison.OrdinalIgnoreCase);
                if (paste && copiedClipboardSequence != DesktopInput.GetClipboardSequenceNumber())
                    throw new InvalidOperationException("Copy the intended source in this task before pasting it.");
                var recentSwitches = steps.TakeLast(4).Where(step => step.Action == "switch_window").ToArray();
                if (proposal.Kind == "switch_window" && recentSwitches.Length == 4 &&
                    recentSwitches.Select(step => step.Target).Distinct().Count() <= 2 &&
                    recentSwitches.Any(step => step.Target == stepTarget))
                    throw new InvalidOperationException("I’m getting stuck between windows. Tell me which app to work in next.");
                if (approval == ApprovalRequirement.Review)
                {
                    takeover.Stop();
                    bool approved = await ReviewStepAsync(operation, proposal, stepTarget);
                    if (!approved || !Gate.IsCurrent(operation.Turn))
                        return;
                }

                if (!SameWindow(owner, target, bounds, rawTitle))
                {
                    // A transient menu may disappear when the review panel takes focus.
                    // The approval applied to the observed surface, so request a new
                    // proposal from the current authorized window without replaying it.
                    if (!Native.IsExpectedForeground(owner) || ++staleRetries > 2)
                        throw new InvalidOperationException("The target changed while waiting for approval.");
                    steps.Add(new(index + 1, proposal.Kind, stepTarget,
                        "No action was sent: the observed surface changed during review. Inspect the current surface and choose a different path."));
                    officeFocusEstablished = false;
                    continue;
                }

                SetPhase("Working");
                Status(proposal.Message);
                highlight.HideMark();
                drawings.Hide();
                RestoreTargetFocus();
                if (!takeover.Start())
                    throw new InvalidOperationException("Windows could not monitor input takeover.");
                bool claimed = false;
                bool Claim()
                {
                    claimed = !operation.Token.IsCancellationRequested &&
                        (!paste || copiedClipboardSequence == DesktopInput.GetClipboardSequenceNumber()) &&
                        SameWindow(owner, target, bounds, rawTitle) &&
                        Gate.TryDispatch(operation.Turn, index);
                    return claimed;
                }

                uint clipboardBefore = copy ? DesktopInput.GetClipboardSequenceNumber() : 0;
                var task = DispatchStepAsync(target, bounds, rawTitle, observation, control, proposal, choices, Claim,
                    operation.Token, officeFocusEstablished);
                dispatch = task;
                bool applied;
                try { applied = await task.WaitAsync(operation.Token); }
                finally { if (!Gate.IsCurrent(operation.Turn)) takeover.Stop(); }

                if (!Gate.IsCurrent(operation.Turn))
                    return;
                if (!applied)
                {
                    if (claimed || !Native.IsExpectedForeground(owner) ||
                        (paste && copiedClipboardSequence != DesktopInput.GetClipboardSequenceNumber()) ||
                        ++staleRetries > 2)
                        throw new InvalidOperationException("Windows could not verify the requested action. Check the app before retrying.");

                    steps.Add(new(index + 1, proposal.Kind, stepTarget,
                        "No action was sent: Windows could not verify the target. Inspect the current surface and choose a different path."));
                    officeFocusEstablished = false;
                    continue;
                }
                staleRetries = 0;

                if (proposal.Kind is "switch_window" or "launch_app")
                {
                    priorWindow = new(title, controls, image);
                    officeFocusEstablished = false;
                }
                else if (proposal.Kind is "click" or "double_click" or "drag" or "keypress" or "invoke")
                    officeFocusEstablished = true;

                if (copy)
                {
                    await Task.Delay(100, operation.Token);
                    uint sequence = DesktopInput.GetClipboardSequenceNumber();
                    copiedClipboardSequence = sequence != clipboardBefore ? sequence : null;
                }
                steps.Add(new(index + 1, proposal.Kind, stepTarget, "Windows confirmed action dispatch. Observe the result before the next step.", proposal.Message));
                if (!workflow || proposal.ContinueWorkflow != true)
                {
                    Status("Action applied.");
                    spokenReply = "Done.";
                    SetPhase("Done");
                    RememberExchange(owner, prompt, string.Join("\n", steps.Select(step => $"{step.Action}: {step.Target}")));
                    completed = true;
                    ClearReview();
                    break;
                }

                // SendInput queues characters for the application. Allow custom document
                // editors to consume the text and repaint before capturing the verification frame.
                int settleDelay = proposal.Kind == "type_text"
                    ? Math.Clamp(Preferences.StepDelay + (proposal.Text?.Length ?? 0) * 12, 700, 2500)
                    : Preferences.StepDelay;
                await Task.Delay(settleDelay, operation.Token);
            }

            if (completed && fromVoice && voiceSession && spokenReply is { Length: > 0 } answer && Gate.IsCurrent(operation.Turn))
                completed = await SpeakReplyAsync(answer, operation);

            if (!completed && Gate.IsCurrent(operation.Turn))
            {
                CancelTurn();
                Notice("The task reached its step limit. Check the progress and continue with a fresh request.");
                SetPhase("Paused");
            }
        }
        catch (OperationCanceledException) when (!Gate.IsCurrent(operation.Turn)) { }
        catch (Exception error)
        {
            ReportError(error, operation);
        }
        finally
        {
            if (Gate.IsCurrent(operation.Turn) && review is not null)
                ClearReview();
            FinishOperation(operation);
        }

        if (completed && voiceSession && Gate.IsCurrent(operation.Turn))
        {
            if (HasContinuousVoice)
            {
                capturePausedForText = false;
                ApplyCaptureMute();
                SetPhase(liveMuted ? "Muted" : "Listening");
            }
            else if (!liveMuted)
                await StartVoiceCaptureAsync();
            else
                SetPhase("Muted");
        }
    }

    private static bool SameWindow(DesktopWindow owner, DesktopWindow target, PixelBounds bounds, string title) =>
        owner.TryGetBounds(out _) && Native.IsExpectedForeground(owner) &&
        Native.ActiveSurface(owner).Handle == target.Handle && target.TryGetBounds(out var now) && now == bounds &&
        Native.Title(target.Handle) == title;

    private void Present(Proposal proposal, ControlSnapshot? control, bool showAnswer)
    {
        highlightBounds = control?.Control.Bounds ?? proposal.Rectangle;
        highlightLabel = proposal.Kind == "point" ? Brief(proposal.Message) : null;
        replyNote = null;
        if (proposal.Kind == "answer" && showAnswer)
            conversation.UpdateReply(proposal.Message, streaming: false);
        if (proposal.Kind == "clear_annotations")
            drawings.Clear();
        else if (proposal.Annotations is { Count: > 0 } annotations)
            drawings.Set(annotations);
        Status(proposal.Message);
        AnswerTools.Visibility = !proposal.IsAction ? Visibility.Visible : Visibility.Collapsed;
        CheckTarget();
    }

    private static string DescribeStep(Proposal proposal, string label, IReadOnlyDictionary<string, DesktopWindow> choices,
        string title)
    {
        string detail = proposal.Kind switch
        {
            "switch_window" when proposal.WindowId is { } id && choices.TryGetValue(id, out var window) => "Switch to " + window.Title,
            "launch_app" => "Open " + proposal.AppId,
            "keypress" => "Press " + proposal.Text,
            "type_text" => "Type into the focused field",
            "scroll" => $"Scroll {proposal.Scroll} steps",
            _ => label.Length > 0 ? label : proposal.Kind
        };
        return title + " · " + detail;
    }

    private async Task<bool> ReviewStepAsync(Operation operation, Proposal proposal, string target)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        review = new(operation.Turn, decision);
        ReviewTarget.Text = target;
        ReviewValue.Text = proposal.Kind is "set_text" or "type_text"
            ? "Apply the exact text below." : proposal.Message;
        ReplacementPreview.Text = proposal.Kind is "set_text" or "type_text" ? proposal.Text ?? "" : "";
        ReplacementPreview.Visibility = ReplacementPreview.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Visible;
        highlightLabel = "Click OpenChute to review this action.";
        SetPhase("Review");
        CheckTarget();
        try { return await decision.Task.WaitAsync(operation.Token); }
        finally
        {
            if (review?.Decision == decision)
                ClearReview(clearDrawings: false);
        }
    }

    private void Approve_Click(object sender, RoutedEventArgs args)
    {
        if (review is not { } pending || !Gate.IsCurrent(pending.Turn))
            return;
        ShowPanel(Panel.None);
        pending.Decision.TrySetResult(true);
    }

    private async Task<bool> DispatchStepAsync(DesktopWindow target, PixelBounds bounds, string title,
        WindowObservation observation, ControlSnapshot? control, Proposal proposal, IReadOnlyDictionary<string, DesktopWindow> choices,
        Func<bool> claim, CancellationToken token, bool officeFocusEstablished)
    {
        if (proposal.Kind is "invoke" or "set_text")
        {
            return control is not null && await Task.Run(() => WindowAutomation.Dispatch(target, bounds, title,
                control, proposal, claim, token), token);
        }

        if (proposal.Kind == "wait")
        {
            if (!claim())
                return false;
            await Task.Delay(500, token);
            return true;
        }

        if (proposal.Kind is "switch_window" or "launch_app")
        {
            if (!session.DesktopAuthorized || !claim())
                return false;
            switchingApp = true;
            try
            {
                DesktopWindow? next = proposal.Kind == "switch_window"
                    ? choices.GetValueOrDefault(proposal.WindowId!)
                    : await DesktopApps.LaunchAsync(proposal.AppId!, token);
                if (next is null || !next.TryGetBounds(out _) || WindowAutomation.IsRestricted(next))
                    return false;
                session.AddWindow(next);
                if (!Native.SetForegroundWindow(next.Handle) && Native.GetForegroundWindow() != next.Handle)
                    return false;
                for (int i = 0; i < 10 && Native.GetForegroundWindow() != next.Handle; i++)
                    await Task.Delay(60, token);
                if (Native.GetForegroundWindow() != next.Handle)
                    return false;
                AdoptWindow(next);
                return true;
            }
            finally { switchingApp = false; }
        }

        if (observation.Frame is not { } oldFrame)
            return false;

        // Coordinates must still refer to the same visible image region.
        if (proposal.Rectangle is { } rectangle)
        {
            var fresh = await WindowCapture.GetFrameAsync(target, token);
            if (!RegionMatches(oldFrame.Image, fresh.Image, rectangle))
                return false;
        }
        return await DesktopInput.DispatchAsync(target, bounds, title, proposal, Preferences.StepDelay, claim, token, control, officeFocusEstablished);
    }

    private static bool RegionMatches(BitmapSource before, BitmapSource after, FrameRectangle region)
    {
        if (before.PixelWidth != after.PixelWidth || before.PixelHeight != after.PixelHeight)
            return false;
        int x = before.PixelWidth * region.X / 1000, y = before.PixelHeight * region.Y / 1000;
        int w = Math.Max(1, before.PixelWidth * region.Width / 1000);
        int h = Math.Max(1, before.PixelHeight * region.Height / 1000);
        w = Math.Min(w, before.PixelWidth - x); h = Math.Min(h, before.PixelHeight - y);
        if (w <= 0 || h <= 0)
            return false;
        int stride = w * 4;
        byte[] old = new byte[stride * h], current = new byte[stride * h];
        var rectangle = new Int32Rect(x, y, w, h);
        before.CopyPixels(rectangle, old, stride, 0);
        after.CopyPixels(rectangle, current, stride, 0);
        int changed = 0;
        for (int i = 0; i < old.Length; i += 4)
            if (Math.Abs(old[i] - current[i]) + Math.Abs(old[i+1] - current[i+1]) + Math.Abs(old[i+2] - current[i+2]) > 45)
                changed++;
        return changed <= w * h * .08;
    }

    private void AdoptWindow(DesktopWindow window)
    {
        refreshingWindows = true;
        try
        {
            var windows = DesktopWindow.Enumerate();
            TargetPicker.ItemsSource = windows;
            TargetPicker.SelectedItem = windows.FirstOrDefault(item => item.Handle == window.Handle) ?? window;
        }
        finally { refreshingWindows = false; }
        session.Select(window, preserveConversation: true);
        monitoredTarget = window;
        monitoredBounds = window.TryGetBounds(out var bounds) ? bounds : null;
        sharing = (window, SelectedConnection);
        lastExternalForeground = window.Handle;
        PositionIndicator();
        RefreshLiveFrames(window);
    }

    private IReadOnlyList<ConversationTurn> CombinedHistory(DesktopWindow target)
    {
        var remembered = Preferences.RememberConversations
            ? (settings.Memories ?? []).Where(item => item.App == target.ProcessName)
                .Select(item => new ConversationTurn(item.Request, item.Result))
            : [];
        return remembered.Concat(session.History).TakeLast(12).ToArray();
    }

    private void RememberExchange(DesktopWindow target, string request, string result)
    {
        session.Remember(request, result);
        if (!Preferences.RememberConversations)
            return;
        var memories = (settings.Memories ?? []).Append(new RememberedExchange(target.ProcessName,
            request[..Math.Min(2000, request.Length)], result[..Math.Min(2000, result.Length)])).TakeLast(30).ToArray();
        SaveSettings(settings with { Memories = memories });
    }

    private void InterruptForUser()
    {
        if (work is null || requestingPermission || review is not null)
            return;

        bool keepListening = HasContinuousVoice && voiceSession;
        CancelTurn(preserveVoice: keepListening);
        if (keepListening)
        {
            capturePausedForText = false;
            ApplyCaptureMute();
        }
        SetPhase(keepListening ? (liveMuted ? "Muted" : "Listening") : "Paused");
        Status("You took control. Give another instruction when ready.");
    }

    private void ClearDrawings_Click(object sender, RoutedEventArgs args)
    {
        drawings.Clear();
        conversation.Clear();
        highlightBounds = null;
        replyNote = null;
        highlight.HideMark();
    }
}
