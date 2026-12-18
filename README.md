# OpenChute

OpenChute is an independent, open-source Windows assistant for the window you choose. Ask a question in text or by voice, get a highlight on that window, or review and approve one button click or text edit.

## Download for Windows

1. Use Windows 11 24H2 or newer. Download the ZIP and matching `.sha256` file for your **System type** in **Settings → System → About**. Choose `win-x64` for x64 or `win-arm64` for Arm64. [GitHub Releases](https://github.com/ZoneoutReal/openchute/releases)
2. Verify the SHA-256 checksum, extract the entire ZIP, and open **OpenChute.exe**. The preview packages are unsigned and bundle the .NET runtime.

To verify a ZIP in PowerShell, compare the output with the value in its matching `.sha256` file.

```powershell
Get-FileHash .\OpenChute-0.1.0-win-x64.zip -Algorithm SHA256
```

## Try OpenChute

The current source build opens as a small icon and status at the top of the screen. The published 0.1.0 preview uses the earlier Guide and Act interface. [Preview guide](https://github.com/ZoneoutReal/openchute/blob/v0.1.0/README.md)

1. Right-click the icon and choose **Settings** to connect a model. Voice activation uses a saved OpenAI API key.
2. Focus the app you want help with and press **Ctrl + Alt + Space**. Grant the first-use permissions, then speak when the icon says **Listening**. OpenChute submits the request after a pause and returns to listening after a successful answer.
3. Press **Ctrl + Alt + T** to type a request instead. Press Enter to submit and Shift + Enter for a new line.
4. If the icon says **Review**, click it to see the proposed click or text edit. Choose **Apply once** to authorize the action.

While a session is running, click the icon, press **Ctrl + Alt + Space**, or press Escape twice to stop. A click or edit Windows already received may finish. Right-click the icon for the last response, settings, and quit.

## Connect a model

| Connection | Setup |
| --- | --- |
| OpenAI API key | Enter your key under **Settings**, choose **Save key**, then select **OpenAI API key**. The default model is `gpt-6.2-sol`. Select a model with image and structured-output support if your API project has different access. |
| ChatGPT plan | Choose **Continue with ChatGPT** and review the permissions in your browser. Select **ChatGPT plan** and an eligible model in OpenChute. ChatGPT plan usage is subject to account, workspace, and model availability. |
| Offline demo | Built-in mode for basic commands using Windows accessibility information. |

OpenChute uses local speech activity detection to submit a short recording automatically at the end of an utterance. Transcription uses the saved OpenAI API key. Settings allows a separate model connection for the response. Windows voice typing (**Windows + H**) also works in optional text entry.

See [privacy and data handling](docs/privacy.md) and the [QA report](docs/qa.md) for scope and verification. See the [session overlay design](docs/session-ux.md) for the current source build.

## Feedback and contributions

Tell us which app you tried, what you asked OpenChute to do, and what happened. Bug reports, feature requests, and feedback on the workflow are welcome. [Open an issue](https://github.com/ZoneoutReal/openchute/issues/new)

Pull requests are welcome for fixes, features, and documentation. Include what changed and how you tested it. [Pull requests](https://github.com/ZoneoutReal/openchute/pulls)

## Build and test

Install the .NET 10 SDK and Python 3.11 or newer. An interactive Windows 11 desktop is required for the Windows smoke test.

```powershell
dotnet build OpenChute.slnx -c Release
dotnet test tests/OpenChute.Tests -c Release
python scripts/package.py
```

The package script writes unsigned, self-contained Windows ZIPs and checksums to `artifacts/`. The deterministic tests run on any .NET 10 development OS. The [desktop test procedure](docs/qa.md) covers window capture and real UI Automation with a synthetic desktop fixture.

[MIT license](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)
