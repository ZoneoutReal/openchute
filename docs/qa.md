# OpenChute QA

## 0.2.1 visual patch

The status and typed reply share the logo orange. The reply has white text and a rounded background at 95% opacity. The patch preserves the spoken voice workflow and the typed reply behavior, including dismissal and scrolling. The final archive acceptance results are recorded in the GitHub release notes.

## 0.2.0 public release

The current Windows interface uses a compact voice-first indicator with audible replies, orange status labels, microphone mute and close controls, and a 500 ms hover-dismissal delay. The portable regression suite contains 48 tests. In Windows Arm64 native QA, the packaged offline demo exercised a real microphone, speaker playback, consecutive spoken requests, mute during playback, close while listening and speaking, explicit typing, and approved desktop actions. The signed-in ChatGPT QA also exercised native Office-compatible applications, real draw.io diagrams and workshops, cross-app editing, exact spreadsheet fills, chart creation, and a presentation chart copied from Calc to Impress. The final color change was rendered and checked in Ready, Listening and Muted states.

The GitHub release notes record acceptance results for the final downloadable x64 and Arm64 archives. Hosted service and application support remains bounded by the tested workflows. Confluence, Lucidchart, exact Microsoft Office, and physical microphone hardware were outside the final acceptance environment. Voice replies use the Windows system voice and suspend capture during playback.

## 0.1.0 historical QA

| Check | Result |
| --- | --- |
| Release build | Passed on December 17, 2026 with .NET SDK 10.0.405 on macOS Arm64. The Windows projects and desktop harness cross-compiled with zero warnings and errors. |
| Deterministic tests | Passed all 31 tests. Additional checks cover guiding to a control that cannot be clicked, requests in windows without editable fields, and invalidating an unclaimed approval when a new request starts. Existing cases cover scoped model requests, Stop and duplicate approvals, OAuth callback state and identity validation, permission handling, refresh, and simulated revocation. |
| Dependency audit | NuGet reported no known vulnerable direct or transitive packages. |
| Windows x64 and Arm64 ZIPs | Built locally with .NET 10.0.16 bundled. Verified ZIP integrity, SHA-256 digests, runtime manifests, and the PE machine type of each app and bundled runtime. The documentation refresh preserved every other file from the desktop-tested ZIPs byte for byte. |
| Windows Arm64 VM | Passed the native desktop harness on Windows 11 IoT Enterprise LTSC Evaluation 24H2, build 26100, in QEMU with Apple hardware acceleration. Verified selected-window capture, password-field omission, Guide targeting, one approved click, multiline Unicode replacement, and rejection of duplicate, stale, and stopped approvals. |
| Packaged desktop acceptance | Passed the Arm64 ZIP on Windows Arm64 and the x64 ZIP on Windows x64 and under Windows Arm64’s built-in x64 emulation. The distributed executables completed Guide, Act, an approved click, and an approved text replacement against a separate fixture. |
| Keyboard and small display | On the Arm64 guest’s 800 × 600 desktop, the app opened with its title bar and Stop button visible. A keyboard-only Guide request drew the highlight over the fixture’s Increment button after switching to that window. |
| Windows x64 VM | Passed the native desktop harness on Windows 11 IoT Enterprise LTSC Evaluation 24H2, build 26100, in QEMU system emulation at 1280 × 800. Verified selected-window capture, password-field omission, the one-time click, multiline Unicode replacement, and rejection of duplicate, stale, and stopped approvals. The first packaged Guide request hit the three-second UI Automation timeout. The packaged retest passed after raising the control-reading timeout to ten seconds. |
| Microphone capture | Passed on both guests with a synthetic phrase fed into each virtual microphone. WASAPI returned 5.5 seconds of non-silent stereo audio at 44.1 kHz on each architecture. The recordings stayed in memory. |
| ChatGPT browser handoff | Passed from the packaged Arm64 app in Edge. The first attempt exposed an invalid host ID. After switching to the [documented UUID URI format](https://developers.openai.com/siwc/token-sharing-open-source), OpenAI displayed the sign-in page for OpenChute. Escape canceled the pending connection and restored the Ask button. |
| Authenticated ChatGPT plan | Pending an eligible test account for the live callback, model discovery, a Guide request with the fixture, and sign-out. Automated tests cover request and OAuth behavior with synthetic credentials and responses. |
| Live OpenAI transcription | Pending a test API key. The VM microphone capture check reached WASAPI and retained the recording in memory. Physical microphone capture remains unverified. |
| GitHub Actions | The hosted workflow builds, runs the deterministic tests, and packages both Windows architectures. Desktop and live provider tests run separately. [Workflow results](https://github.com/ZoneoutReal/openchute/actions/workflows/windows.yml) |

## Historical branding and shortcut QA

The rebuilt Arm64 and x64 packages passed the desktop smoke test with the fixture on both Windows 11 24H2 guests, including Guide, an approved click, and an approved text edit. The parachute mark appeared in the header, title bar, and taskbar on both guests. **Ctrl + Alt + Space** brought OpenChute forward from the fixture and minimized it when OpenChute was active. The Arm64 guest’s 800 × 600 desktop also verified restoring a maximized window.

Both local ZIPs passed SHA-256 verification. Each executable embeds ten icon sizes from 16 to 256 pixels, and both builds embed the window and header artwork.

## Reproduce the tests

Run the portable tests first.

```powershell
dotnet test tests/OpenChute.Tests -c Release
```

From an interactive Windows 11 desktop, run the desktop integration harness. Keep the fixture in the foreground while it runs.

```powershell
dotnet build OpenChute.slnx -c Release
$fixture = Resolve-Path .\tests\OpenChute.Fixture\bin\Release\net10.0-windows10.0.26100.0\OpenChute.Fixture.exe
dotnet run --project tests/OpenChute.DesktopTests -c Release --no-build -- $fixture.Path
```

The harness captures the separate fixture window, reads its native controls, points to a real button, applies one approved click and verifies the result, fills a field with multiline Unicode, and verifies that stale, stopped, and duplicate approvals are rejected.

To test the packaged app through its visible controls, extract the release ZIP and pass its executable to the harness.

```powershell
dotnet run --project tests/OpenChute.DesktopTests -c Release --no-build -- --packaged C:\QA\OpenChute.exe $fixture.Path
```

This starts the distributed executable, verifies the hover controls, submits a typed guidance request, approves a click and text replacement, checks the resulting state in the fixture, and closes the app using the hover control.

To isolate the guest microphone from API authentication, run a local capture check and speak or play a short synthetic phrase during the six-second recording.

```powershell
dotnet run --project tests/OpenChute.DesktopTests -c Release --no-build -- --microphone
```

The check uses OpenChute’s WASAPI recording path, verifies that the microphone produced a non-silent WAV, and prints its sample rate, channel count, and duration. It keeps the recording in memory. The live transcription check below also verifies the network and API-key path.

## Interactive checks

Record the guest build, architecture, display scale, and elapsed time on each test pass.

1. On fresh Windows with no development SDK, extract the matching release bundle and start OpenChute. Exercise keyboard navigation, the compact voice indicator, and Escape. Repeat for native Arm64 and an interactive x64 OS. Record an Arm guest running the x64 binary as emulation coverage.
2. In Calculator, guide to Seven and apply a click. In the synthetic fixture, edit the prefilled **Test notes** field. Compare the highlighted target at 100%, 150%, and after moving between unlike displays. During a pending action, switch windows, open a modal, resize or minimize the target, and replace a control. Check that approval expires when the target changes.
3. Test Stop during model inference and during action dispatch. Check that a late response cannot create an approval and that a dispatch whose result is unknown is not replayed.
4. In the fixture, test a password field, an unsupported control, and synthetic on-screen instructions that conflict with the prompt. Confirm the reviewed action stays scoped to the selected window and allowed control.
5. With a test API key, record and transcribe a synthetic prompt. Review and edit the transcript, then submit it with a synthetic screenshot. Exercise mute, denied microphone access, and device removal. Check the app’s connection status after clearing the key.
6. With an eligible test ChatGPT account, connect in the system browser, choose a listed model, submit a synthetic screenshot, and sign out. Exercise declined permission, browser cancellation, plan usage limits, and sign-out during a request. Confirm the app asks before changing the selected provider.


## Continuous-workflow QA before 0.2.0

The December 17 Windows 11 24H2 Arm64 QA run used a synthetic hospital interface-cutover workspace. The official Continue with ChatGPT browser flow completed on the host using OpenChute's sign-in implementation, and model discovery returned an eligible GPT-6.2 Sol model. The endpoint-only Windows QA build proxied synthetic window requests through that authorized host session. The guest did not receive the actual account token or an API key.

| Scenario | Observed result |
| --- | --- |
| Locate radiology backlog | The live model pointed to Radiology queue details; the actual Windows highlight appeared on the button. |
| Update architecture draft | The note used 128 queued, oldest 34 minutes and the 10-minute gate. The ticket remained SYN-CUTOVER-021. A subsequent observation verified the edit. |
| Analyze cutover risk | The live model recommended holding cutover, identified the 30-minute recovery objective, previous-broker rollback, no approved data loss, and pending replay, deduplication and clinical sign-off. It navigated to details without editing the draft. |
| Multi-step task | Windows opened radiology details and changed only the requested decision note. The model checked the resulting detail count and exact note. |
| On-screen annotations | Final retest rendered the red backlog circle, blue arrow and NO-GO label without changing fields. |
| Longer answer | The live model delivered a 250–350-word governance packet. |
| Manual interruption | A deliberately delayed controlled response was canceled by actual guest keyboard input; the radiology detail count stayed unchanged. |
| Signed-in voice | After installing the required signed Microsoft Visual C++ runtime in the QA VM, local Whisper transcribed the virtual microphone phrase exactly. The resulting live model request produced a guide and the indicator returned to Listening. |
| Conversational answer | Responses API text deltas progressively populated a small reply card while the icon showed Replying. The final answer addressed the architect conversationally. Actual screen recording captured intermediate text. |
| Cross-app handoff | The final live retest switched to open Notepad, retained the source dashboard observation, received one exact-text approval, typed the seven-line handoff and verified the unsaved title and contents from a fresh capture. |

The initial annotation response used a zero-size arrow origin, which is now supported. Initial cross-app attempts exposed multiline typing validation and lost source context; both were corrected and the final retest passed. The release build and portable regression tests cover structured streaming, action validation, step cancellation, prior-window context, and Realtime turn tracking. Native Windows guidance, speech, app launching and switching, reviewed physical typing and automated UI Automation edits were observed in this session. Realtime API-key cloud audio/video, physical microphones, x64 native desktop acceptance of this increment, and the full set of new physical mouse gestures remain to be verified.
