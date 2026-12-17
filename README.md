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

1. Open an app you use and select its window in OpenChute. For free-form requests, connect a model under **Model and sign-in**.
2. In **Guide**, ask a question about that window, such as **Where do I change the export format?** Choose **Ask**, then return to the window to see the highlight.
3. Use **Act** when you want a click or text edit. Review the app, control, and exact replacement text shown, then choose **Apply once**.

Some custom controls only support guidance. Use **Stop** or **Escape** to cancel pending work. Windows may finish a click or edit after dispatch.

In builds from current source, press **Ctrl + Alt + Space** to bring up OpenChute while it’s running. Press the shortcut again with OpenChute in focus to minimize it.

## Connect a model

| Connection | Setup |
| --- | --- |
| OpenAI API key | Enter your key under **Model and sign-in**, choose **Save key**, then select **OpenAI API key**. The default model is `gpt-6.2-sol`. Select a model with image and structured-output support if your API project has different access. |
| ChatGPT plan | Choose **Continue with ChatGPT** and review the permissions in your browser. Select **ChatGPT plan** and an eligible model in OpenChute. ChatGPT plan usage is subject to account, workspace, and model availability. |
| Offline demo | Built-in mode for basic commands using Windows accessibility information. |

Hold **Hold to talk** or focus it and hold **Space** to record. Grant first-use consent, then hold again to speak. OpenChute sends the recording for transcription using your saved OpenAI API key. Edit the transcript and choose **Ask** when ready. Windows voice typing (**Windows + H**) can dictate into the request box with either model connection.

See [privacy and data handling](docs/privacy.md) and the [QA report](docs/qa.md) for scope and verification.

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
