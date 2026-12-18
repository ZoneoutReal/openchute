# OpenChute

OpenChute is an independent, open-source Windows assistant. Ask questions by voice or text, get guidance directly on the work surface, and carry out multi-step desktop tasks within windows you authorize.

## Download for Windows

1. Use Windows 11 24H2 or newer. Download the matching **System type** in **Settings → System → About**. Choose `win-x64` for x64 or `win-arm64` for Arm64. [Latest GitHub release](https://github.com/ZoneoutReal/openchute/releases/latest)
2. If the release includes a setup executable, verify its matching SHA-256 checksum and run it to install OpenChute for your Windows account. Alternatively, verify and extract the entire portable ZIP, then open **OpenChute.exe**. Current builds are unsigned and bundle the .NET runtime.

Setup creates a Start Menu shortcut and registers OpenChute in Installed Apps. A successful upgrade retains the previous version for recovery. Uninstall preserves protected settings and the downloaded speech model. In the development build, Settings checks the public GitHub releases for compatible updates automatically while idle. Install a verified update when your conversation is finished.

To verify a ZIP in PowerShell, compare the output with the value in its matching `.sha256` file.

```powershell
Get-FileHash .\OpenChute-0.2.1-win-x64.zip -Algorithm SHA256
```

## Try OpenChute

OpenChute opens as a small orange icon and status label at the top of the screen. Hover for microphone and close controls, then talk naturally while you work.

1. Right-click the icon and choose **Settings** to connect a model. Choose Continue with ChatGPT to use an eligible ChatGPT plan, or connect an OpenAI API key.
2. Focus the app you want help with and press **Ctrl + Alt + Space**. Grant the first-use permissions, then speak when the icon says **Listening**. OpenChute submits the request after a pause, speaks the reply using the Windows system voice, and returns to listening. Hover over the icon to reveal microphone and close controls. The microphone turns red with a slash when muted.
3. Press **Ctrl + Alt + T** to type a request instead. Press Enter to submit and Shift + Enter for a new line. Typed replies appear progressively in a rounded, slightly translucent orange card with white text.
4. Routine navigation and local draft edits can run automatically. If the icon says **Review**, click it to inspect the proposed action. Choose **Apply once** to authorize that step.

Interrupt work with your voice or by taking control of the desktop. During a spoken reply, microphone capture pauses to avoid echo. Click the icon or press **Ctrl + Alt + Space** while a reply is speaking to interrupt it and keep the conversation open. Click the icon again while listening, choose Stop, or press Escape twice to end the session. A click or edit Windows already received may finish. Right-click the icon for the last response, settings, and quit.

## Connect a model

| Connection | Setup |
| --- | --- |
| OpenAI API key | Enter your key under **Settings**, choose **Save key**, then select **OpenAI API key**. The default model is `gpt-6.2-sol`. Select a model with image and structured-output support if your API project has different access. |
| ChatGPT plan | Choose **Continue with ChatGPT** and review the permissions in your browser. Select **ChatGPT plan** and an eligible model in OpenChute. ChatGPT plan usage is subject to account, workspace, and model availability. |
| Offline demo | Built-in mode for basic commands using Windows accessibility information. |

ChatGPT plan sign-in supports text and images. Voice in this mode is transcribed locally with Whisper; first use downloads a verified 142 MB English speech model after consent. Install the current [Microsoft Visual C++ Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist/) if Windows does not already have it. The download is also available in Settings. An API-key connection supports streaming microphone audio and window images through the Realtime API. Standard utterance transcription is also available in Settings. Windows voice typing (**Windows + H**) works in optional text entry. [ChatGPT plan API scope](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations)

Settings controls automatic actions, multi-app access, speech mode, task speed, model effort, shortcut selection, indicator position, custom instructions, and optional local conversation memory.

See [privacy and data handling](docs/privacy.md), the [QA report](docs/qa.md), and the [1.0 acceptance criteria](docs/1.0-readiness.md) for scope and verification. See the [session overlay design](docs/session-ux.md) for the current source build.

## Feedback and contributions

Tell us which app you tried, what you asked OpenChute to do, and what happened. Bug reports, feature requests, and feedback on the workflow are welcome. [Open an issue](https://github.com/ZoneoutReal/openchute/issues/new)

Pull requests are welcome for fixes, features, and documentation. Include what changed and how you tested it. [Pull requests](https://github.com/ZoneoutReal/openchute/pulls)

## Build and test

Install the .NET 10 SDK and Python 3.11 or newer. An interactive Windows 11 desktop is required for the Windows smoke test.

```powershell
dotnet build OpenChute.slnx -c Release
dotnet test tests/OpenChute.Tests -c Release
python scripts/package.py
# Include the native Windows setup executable
python scripts/package.py --installer
```

The package script writes unsigned, self-contained Windows ZIPs, optional native per-user setup executables, and checksums to `artifacts/`. The deterministic tests run on any .NET 10 development OS. The [desktop test procedure](docs/qa.md) covers window capture and real UI Automation with a synthetic desktop fixture.

[MIT license](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)
