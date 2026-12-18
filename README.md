# OpenChute

OpenChute is an independent, open-source Windows assistant for the window you choose. Ask a question in text or by voice, get a highlight on that window, or review and approve one button click or text edit.

## Download for Windows

1. Use Windows 11 24H2 or newer. Download the ZIP and matching `.sha256` file for your **System type** in **Settings → System → About**. Choose `win-x64` for x64 or `win-arm64` for Arm64. [GitHub Releases](https://github.com/ZoneoutReal/openchute/releases)
2. Verify the SHA-256 checksum, extract the entire ZIP, and open **OpenChute.exe**. The preview packages are unsigned and bundle the .NET runtime.

To verify a ZIP in PowerShell, compare the output with the value in its matching `.sha256` file.

```powershell
Get-FileHash .\OpenChute-0.1.0-win-x64.zip -Algorithm SHA256
```

## Try the session overlay

The steps below use the current source build. The published 0.1.0 preview uses separate Guide and Act controls. [Preview guide](https://github.com/ZoneoutReal/openchute/blob/v0.1.0/README.md)

1. Open an app you use. While OpenChute is running, press **Ctrl + Alt + Space** to open the overlay with that window selected. You can also select a window in the overlay.
2. Type a request and press **Enter** or choose **Send**. With the offline demo, try **point to Seven** in Calculator. Connect a model under **Settings** for free-form requests.
3. Ask where a control is to see its highlight. When you request an edit or click, check the target and any replacement text before choosing **Apply once**.

Use **Stop** or **Escape** to cancel. Windows may finish a click or edit after dispatch. Press the shortcut again to minimize the overlay.

## Connect a model

| Connection | Setup |
| --- | --- |
| OpenAI API key | Enter your key under **Model and sign-in**, choose **Save key**, then select **OpenAI API key**. The default model is `gpt-6.2-sol`. Select a model with image and structured-output support if your API project has different access. |
| ChatGPT plan | Choose **Continue with ChatGPT** and review the permissions in your browser. Select **ChatGPT plan** and an eligible model in OpenChute. ChatGPT plan usage is subject to account, workspace, and model availability. |
| Offline demo | Built-in mode for basic commands using Windows accessibility information. |

Choose **Voice** to record and **Send voice** when you finish. OpenChute transcribes the recording using your saved OpenAI API key and submits it to the selected connection. **Stop** or **Escape** discards an active recording. Windows voice typing (**Windows + H**) can dictate into the request box with either model connection.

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
