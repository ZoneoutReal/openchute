# OpenChute voice indicator

The current Windows design follows the interaction pattern in Skydive's launch demos. In the product film around 0:06, a small icon and listening label occupy a narrow area near the top of the screen. In the Photoshop clip around 0:05–0:08, feedback appears beside a tool in the application itself. The premiere editing film shows successive spoken instructions while the editing application stays in view. Independent testing also caught the indicator changing between Listening and Working. [Product film](https://player.vimeo.com/video/1255049710?h=7dc4f241f3) · [Photoshop clip](https://player.vimeo.com/video/1254654048?h=2fd66cbc22) · [Editing film](https://player.vimeo.com/video/1255223692?h=1bc8d5f2d1) · [Status captures](https://www.aydesign.ai/blog/ai-agent-user-interface-skydive)

OpenChute uses its own orange parachute icon, an orange status label with white text and a separate click-through annotation window. The default surface contains the icon and current state. Hovering reveals a microphone at its lower left and a close button at its lower right. Both remain visible for 500 milliseconds after the pointer leaves the controls, and stay visible while the pointer is over either button. Text entry, connection settings, full answers, and exact action reviews are opened on demand.

## Session behavior

- Press **Ctrl + Alt + Space** from the app in use. The foreground window is selected for the voice session. First use asks for microphone and window or multi-app sharing consent as needed.
- Speak when the state reads Listening. Voice activity detection splits speech into requests. The indicator moves through Listening, Thinking, Working, and Review as needed. The response is spoken through the Windows system voice while the indicator says Speaking. Microphone capture pauses during playback to avoid transcribing the assistant’s own response. Guidance highlights remain near the relevant control. Action progress stays in the indicator. After playback the indicator resumes Listening, unless the microphone was explicitly muted.
- Press **Ctrl + Alt + T** to switch to an optional text field. Submit with Enter. Typed answers stream into a scrollable, rounded orange reply card with white text and a slightly translucent background. Recent completed exchanges provide context for follow-up requests.
- Hover and click the gray microphone to mute the microphone. Its glyph and slash turn red. Click again to unmute. The close button exits OpenChute and stops capture and playback.
- Routine navigation or draft edits can execute automatically. Other proposed actions show Review and may highlight the control. Click the indicator to open its review. Apply once uses native control revalidation before dispatch.
- Click the indicator while listening or working, use the session shortcut, or press Escape twice within one second to interrupt the active session. Escape while a panel has focus also cancels. The foreground app receives a normal single Escape.
- Right-click the icon for Settings, Last response, Review action, Hide and Quit.

## Workflow architecture

```mermaid
flowchart LR
    Trigger["Icon or shortcut"] --> Session["Authorized desktop session"]
    Session --> Voice["Local speech or Realtime"]
    Voice --> Observe["Capture active window and controls"]
    Observe --> Model["Choose next step"]
    Model --> Answer["Answer or draw on screen"]
    Model --> Decision["Local action policy"]
    Decision -->|Review needed| Review["Review"]
    Decision -->|Routine| Dispatch["Revalidate and dispatch"]
    Review -->|Approved| Dispatch
    Dispatch --> Observe
    Answer --> Session
    Interrupt["Voice or manual input"] -->|Invalidate current generation| Session
```

An authorized session supports up to 64 observed steps within eight minutes. Native owned dialogs and palettes can be observed within the authorized application. Reviewed cut operations are available for explicitly selected content in supported local Office document editors. Each step rechecks the target window, relevant control or image region, focus, action policy, and cancellation generation. Failed or unverified steps stop the task. Cross-window selection stays within the authorized scope, and launching an app requires review. Mouse, keyboard, scroll and drag are available through Windows input with local validation. Rich annotations include rectangles, circles, arrows, labels and checklists.

Continue with ChatGPT uses local Whisper transcription and the eligible Responses API for window observations. Local speech requires the Microsoft Visual C++ Redistributable and downloads the English speech model after consent. API-key Realtime mode uses the public WebSocket audio and image protocol with semantic voice activity detection. The voice router supplies the desktop workflow with a spoken request. Both paths share the same cancellation and authorization boundaries. Settings provides model effort, action speed, session preferences, and optional local memory.

For typed requests, the reply card receives the response message incrementally from the Responses API. Action proposals are validated in full before review or execution. The card appears without taking foreground focus, supports scrolling and dismissal, and clears on the next request. Spoken replies use the validated response and local Windows speech synthesis. The last response remains available through the indicator’s context menu.
