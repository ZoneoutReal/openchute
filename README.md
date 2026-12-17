# OpenChute

OpenChute is an independent, open-source Windows assistant for the window you choose. Ask a question in text or by voice, get a highlight on that window, or review and approve one button click or text edit.

## Download the Windows preview

1. Use Windows 11 24H2 or newer. Download the ZIP and matching `.sha256` file for your **System type** in **Settings → System → About**. Choose `win-x64` for x64 or `win-arm64` for Arm64. [GitHub Releases](https://github.com/ZoneoutReal/openchute/releases)
2. Verify the SHA-256 checksum, extract the entire ZIP, and open **OpenChute.exe**. The preview packages are unsigned and bundle the .NET runtime.

To verify a ZIP in PowerShell, compare the output with the value in its matching `.sha256` file.

```powershell
Get-FileHash .\OpenChute-0.1.0-win-x64.zip -Algorithm SHA256
```

In builds from current source, press **Ctrl + Alt + Space** to bring up OpenChute while it’s running. Press the shortcut again with OpenChute in focus to minimize it.

## Try it offline

1. Open Calculator and select its window in OpenChute. Leave **Offline demo** selected. Type **point to Seven**, choose **Ask**, and bring Calculator to the foreground to see the highlight.
2. Select **Act**, ask **click Seven**, and choose **Apply once** after reviewing the proposed click.
3. Select a window with a writable text field. Ask **type hello** in **Act**, review the replacement text, and choose **Apply once**.

## Connect a model

| Connection | Setup |
| --- | --- |
| Offline demo | Included. Handles the example commands locally using Windows accessibility metadata. |
| OpenAI API key | Enter your key under **Model and sign-in**, choose **Save key**, then select **OpenAI API key**. The default model is `gpt-6.2-sol`. Select a model with image and structured-output support if your API project has different access. |
| ChatGPT plan | Choose **Continue with ChatGPT** and review the permissions in your browser. Select **ChatGPT plan** and an eligible model in OpenChute. ChatGPT plan usage is subject to account, workspace, and model availability. |

Hold **Hold to talk** or focus it and hold **Space** to record. Grant first-use consent, then hold again to speak. OpenChute sends the recording for transcription using your saved OpenAI API key. Edit the transcript and choose **Ask** when ready. Windows voice typing (**Windows + H**) can dictate into the request box with either model connection.

**Guide** points to a control and gives a short instruction. Bring the target window to the foreground to see the highlight. **Act** displays the app, control, and exact replacement text when relevant. It uses the Windows accessibility patterns exposed by the control. Custom controls that lack those patterns may only support guidance. **Stop** or **Escape** cancels pending work. Windows may finish a click or edit after dispatch.

See [privacy and data handling](docs/privacy.md) and the [QA report](docs/qa.md) for scope and verification.

## Build and test

Install the .NET 10 SDK and Python 3.11 or newer. An interactive Windows 11 desktop is required for the Windows smoke test.

```powershell
dotnet build OpenChute.slnx -c Release
dotnet test tests/OpenChute.Tests -c Release
python scripts/package.py
```

The package script writes unsigned, self-contained Windows ZIPs and checksums to `artifacts/`. The deterministic tests run on any .NET 10 development OS. The [desktop test procedure](docs/qa.md) covers window capture and real UI Automation with a synthetic desktop fixture.

[MIT license](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)
