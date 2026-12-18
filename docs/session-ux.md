# OpenChute voice indicator

The current Windows design follows the interaction pattern in Skydive's launch demos. In the product film around 0:06, a small icon and listening label occupy a narrow area near the top of the screen. In the Photoshop clip around 0:05–0:08, feedback appears beside a tool in the application itself. The premiere editing film shows successive spoken instructions while the editing application stays in view. Independent testing also caught the indicator changing between Listening and Working. [Product film](https://player.vimeo.com/video/1255049710?h=7dc4f241f3) · [Photoshop clip](https://player.vimeo.com/video/1254654048?h=2fd66cbc22) · [Editing film](https://player.vimeo.com/video/1255223692?h=1bc8d5f2d1) · [Status captures](https://www.aydesign.ai/blog/ai-agent-user-interface-skydive)

OpenChute uses its own orange parachute icon, a dark green status label and a separate click-through annotation window. The default surface contains the icon and current state. Text entry, connection settings, full answers, and exact action reviews are opened on demand.

## Session behavior

- Press **Ctrl + Alt + Space** from the app in use. The foreground window is selected for the voice session. First use asks for microphone and selected-window sharing consent as needed.
- Speak when the state reads Listening. Local voice activity detection splits speech into utterances. After speech ends, the indicator moves through Transcribing and Thinking. The reply appears on the work surface. Once a successful read-only request finishes, the indicator resumes Listening.
- Press **Ctrl + Alt + T** to switch to an optional text field. Submit with Enter. The same window and completed exchange provide context for follow-up requests.
- A proposed action shows Review and a highlight at the control. Click the indicator to open its review. Apply once uses native control revalidation before dispatch.
- Click the indicator while listening or working, use the session shortcut, or press Escape twice within one second to interrupt the active session. Escape while a panel has focus also cancels. The foreground app receives a normal single Escape.
- Right-click the icon for Settings, Last response, Review action, Hide and Quit.

## Architecture

```mermaid
flowchart LR
    Launcher["Icon or shortcut"] --> Session["Window session"]
    Session --> Listening["Listen locally"]
    Listening --> VAD["Speech boundary"]
    VAD --> STT["Transcription"]
    STT --> Observe["Selected window observation"]
    Observe --> Provider["Assistant provider"]
    Provider --> Guide["On-screen annotation"]
    Provider --> Review["Pending review"]
    Guide --> Listening
    Review -->|Approved| Dispatch["Revalidate and dispatch"]
    Dispatch --> Listening
    Stop["Click, shortcut, or Escape twice"] -->|Cancel current generation| Session
```

The local audio listener accumulates no more than 30 seconds per segment. Quiet segments rotate locally. Only segments with detected speech go to transcription. The session owns the target identity, cancellation gate, previous completed exchange and visible state. Changing foreground to another app interrupts active capture and invalidates pending work. A new session uses that app's window only after the applicable consent.

The existing Windows Graphics Capture and accessibility services observe the selected window for each request. The model returns a structured answer, annotation, or one proposed action. Windows owns the local approval and dispatch gate. The status icon updates as these operations advance, and the annotation surface follows the validated target rectangle.

This prototype processes the completed utterance before observing the window and requesting a model result. OpenAI's public [Realtime API](https://developers.openai.com/api/docs/guides/realtime-conversations) supports streamed audio, image input, and function calls. A future transport can carry those streams through the same local session and validation boundaries. That increment requires measurement of speech-to-feedback latency, audio cancellation, frame scoping and action verification with a real provider.

## Windows verification

The 37 portable tests passed. On Windows 11 24H2 Arm64 at 800 × 600, the actual Ready indicator measured 50 × 79 pixels and Listening measured 66 × 79 pixels. The composer, target picker, settings, and action review were collapsed. The offline test showed an on-screen callout, opened a review only when the icon was clicked, dispatched one approved action, and canceled a second action with two Escape presses.

The endpoint-only QA build used a virtual microphone with synthetic speech, local Whisper transcription, and controlled model responses. Windows captured a 5.22-second request. End-of-utterance detection automatically sent it, the guide appeared, and Listening resumed while the target app retained foreground focus. A typed follow-up carried the previous request and produced one pending review. Escape canceled the proposal. The direct OpenAI connection and physical microphone require live verification.
