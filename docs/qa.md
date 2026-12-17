# OpenChute 0.1.0 QA

| Check | Result |
| --- | --- |
| Release build | Passed on December 17, 2026 with .NET SDK 10.0.405 on macOS Arm64. The Windows projects and desktop harness cross-compiled with zero warnings and errors. |
| Deterministic tests | Passed all 27 tests, including scoped model requests, cancellation, duplicate approvals, OAuth callback state, identity validation, permission handling, refresh, and simulated revocation. |
| Dependency audit | NuGet reported no known vulnerable direct or transitive packages. |
| Windows x64 and Arm64 ZIPs | Published with .NET 10.0.16 bundled. Verified ZIP integrity, SHA-256 digests, runtime manifests, and the PE machine type of each app and bundled runtime. |
| Windows Arm64 VM | Windows Setup reached its compatibility check. The first firmware image lacked Secure Boot. With Secure Boot firmware and Microsoft keys enrolled, the installer stalled at the boot handoff on the M4 host. An [upstream UTM report](https://github.com/utmapp/UTM/issues/7850) describes the same installer image and host class. OpenChute did not run in this guest. |
| Windows x64 VM | Microsoft’s public ISO download service rejected the x64 request. The x64 desktop and x64-on-Arm runtime checks remain pending. |
| Live microphone and providers | Pending an interactive Windows desktop, a test API key, and an eligible ChatGPT account. Transport and OAuth paths were exercised with synthetic credentials and responses. |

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

## Interactive checks

Record the guest build, architecture, display scale, and elapsed time on each test pass.

1. On fresh Windows with no development SDK, extract the matching release bundle and start OpenChute. Exercise keyboard navigation, default Guide mode, and Escape. Repeat for native Arm64 and an interactive x64 OS. Record an Arm guest running the x64 binary as emulation coverage.
2. In Calculator, guide to Seven and apply a click. In the synthetic fixture, edit the prefilled **Test notes** field. Compare the highlighted target at 100%, 150%, and after moving between unlike displays. During a pending action, switch windows, open a modal, resize or minimize the target, and replace a control. Check that approval expires when the target changes.
3. Test Stop during model inference and during action dispatch. Check that a late response cannot create an approval and that a dispatch whose result is unknown is not replayed.
4. In the fixture, test a password field, an unsupported control, and synthetic on-screen instructions that conflict with the prompt. Confirm the reviewed action stays scoped to the selected window and allowed control.
5. With a test API key, record and transcribe a synthetic prompt. Review and edit the transcript, then submit it with a synthetic screenshot. Exercise mute, denied microphone access, and device removal. Check the app’s connection status after clearing the key.
6. With an eligible test ChatGPT account, connect in the system browser, choose a listed model, submit a synthetic screenshot, and sign out. Exercise declined permission, browser cancellation, plan usage limits, and sign-out during a request. Confirm the app asks before changing the selected provider.
