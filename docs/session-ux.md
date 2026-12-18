# OpenChute session overlay

**Status** · Windows prototype

## Reference

The Skydive product film shows a small listening indicator during the calendar interaction around 0:06 and brief feedback beside the selected event around 0:12. At 1:35–1:53, successive spoken requests refine the visible shader result. The Photoshop clip gives the clearest view of the input and response. It starts with one text field, puts an annotation by the tool around 0:05–0:08, and accepts a follow-up in the same field. The editing film shows spoken refinements during work on the Premiere timeline around 0:44–1:23. [Product film](https://player.vimeo.com/video/1255049710?h=7dc4f241f3) · [Photoshop clip](https://player.vimeo.com/video/1254654048?h=2fd66cbc22) · [Premiere film](https://player.vimeo.com/video/1255223692?h=1bc8d5f2d1)

OpenChute's earlier flow made users pick a window, choose Guide or Act, and wait for results inside a full assistant window. Voice went through a separate transcript review. The redesign brings text, voice, progress, and Stop into a small upper-right overlay with OpenChute's own colors and artwork. The active app remains the work surface.

## Session design

- **Start** — Press **Ctrl + Alt + Space** from the app in use. OpenChute selects that window and focuses Request. The window selector is available for corrections. The header can be dragged.
- **Request** — Type and press **Enter**, or choose **Voice**, speak, then choose **Send voice**. Use **Shift + Enter** for a new line. The provider uses the request to decide whether to explain, highlight, or propose one action.
- **Feedback** — Guidance draws a click-through outline and label at the control. Longer answers appear in a scrollable panel with a copy action. A follow-up carries the previous completed request and result for the same selected window and connection.
- **Review** — Before an edit or click, the overlay shows the target window, the control, and any exact replacement text. **Apply once** dispatches through the existing Windows Automation checks.
- **Interrupt** — **Stop** or **Escape** cancels the current request, clears any undispatched approval, and discards an active recording. Hardware input already dispatched may finish. Moving to another app during an active request invalidates its pending work.

## Architecture

```mermaid
flowchart LR
    Entry["Hotkey, text, or voice"] --> Session["Window session and turn gate"]
    Session --> Observe["Selected window image and accessibility controls"]
    Observe --> Provider["Assistant provider"]
    Provider --> Answer["Answer or anchored guidance"]
    Provider --> Review["Action review"]
    Review -->|Apply once| Dispatch["Revalidate and dispatch through Windows Automation"]
    Stop["Stop or Escape"] -->|Invalidate current turn| Session
```

WPF owns the compact overlay and the independent click-through guidance surface. The window session owns the turn gate and one completed exchange. Window observation collects the current image and controls concurrently when a connected provider is selected. The existing provider and cancellation boundaries stay in the normal entry point. The model proposes one outcome, and the application keeps ownership of approvals and action validation.

The current voice path sends a completed recording for transcription. The connected path observes one selected window per request. Keeping that scope makes user intent, capture, repeatability, and dismissal testable on the Windows prototype.

## Realtime design follow-up

A persistent realtime provider is the next architectural increment if the product requires speech interruption and visible progress before a sentence ends. The public Realtime API documents streamed audio, image inputs, stateful sessions, and function calls. Prototype that transport with selected-window frames, a local stop path and a monotonic request ID. A proposed action must pass the same local validation and approval before any desktop change. Measure time to visible feedback, time from Stop to audio and frame cutoff, and whether focus changes invalidate late results before enabling continuous capture. [OpenAI Realtime conversations](https://developers.openai.com/api/docs/guides/realtime-conversations)

The Windows acceptance path starts a session in another app, points to a specific control, reviews one edit, sends a spoken request, follows up in text, and stops a pending action. Run it with two visible editable fields and at small display sizes to cover ambiguous targets and overlay placement.

## Prototype verification

The portable suite passed **35/35**. On Windows 11 24H2 Arm64 at 800 × 600, the hotkey selected the foreground test app, Enter submitted a request, and the click-through callout appeared at the requested control while the composer stayed open. One approved click ran once. Escape removed a second pending approval and preserved the target state. The offline path explained the ambiguity when the window offered two editable fields.

An endpoint-only QA build recorded a synthetic spoken request through the guest microphone and sent it after local Whisper transcription. Controlled responses exercised the on-screen guidance, a typed follow-up that used the previous request, the scrollable 1,859-character answer with a copy control, and context reset when switching to a second window. These checks exercised the Windows flow and request boundaries. Live model quality and the realtime transport require separate acceptance.
