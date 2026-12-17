# OpenChute 0.1.0 QA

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

## Unreleased branding and shortcut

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

This starts the distributed executable, submits a Guide request, approves an Act click and text replacement, and checks the resulting state in the fixture.

To isolate the guest microphone from API authentication, run a local capture check and speak or play a short synthetic phrase during the six-second recording.

```powershell
dotnet run --project tests/OpenChute.DesktopTests -c Release --no-build -- --microphone
```

The check uses OpenChute’s WASAPI recording path, verifies that the microphone produced a non-silent WAV, and prints its sample rate, channel count, and duration. It keeps the recording in memory. The live transcription check below also verifies the network and API-key path.

## Interactive checks

Record the guest build, architecture, display scale, and elapsed time on each test pass.

1. On fresh Windows with no development SDK, extract the matching release bundle and start OpenChute. Exercise keyboard navigation, default Guide mode, and Escape. Repeat for native Arm64 and an interactive x64 OS. Record an Arm guest running the x64 binary as emulation coverage.
2. In Calculator, guide to Seven and apply a click. In the synthetic fixture, edit the prefilled **Test notes** field. Compare the highlighted target at 100%, 150%, and after moving between unlike displays. During a pending action, switch windows, open a modal, resize or minimize the target, and replace a control. Check that approval expires when the target changes.
3. Test Stop during model inference and during action dispatch. Check that a late response cannot create an approval and that a dispatch whose result is unknown is not replayed.
4. In the fixture, test a password field, an unsupported control, and synthetic on-screen instructions that conflict with the prompt. Confirm the reviewed action stays scoped to the selected window and allowed control.
5. With a test API key, record and transcribe a synthetic prompt. Review and edit the transcript, then submit it with a synthetic screenshot. Exercise mute, denied microphone access, and device removal. Check the app’s connection status after clearing the key.
6. With an eligible test ChatGPT account, connect in the system browser, choose a listed model, submit a synthetic screenshot, and sign out. Exercise declined permission, browser cancellation, plan usage limits, and sign-out during a request. Confirm the app asks before changing the selected provider.
