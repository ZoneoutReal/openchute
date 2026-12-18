# Third-party components

OpenChute includes or uses the following components. This project’s MIT license covers OpenChute’s own source.

| Component | Source and license |
| --- | --- |
| .NET runtime and desktop libraries | [dotnet/runtime](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) · [dotnet/wpf](https://github.com/dotnet/wpf/blob/main/LICENSE.TXT) |
| ASP.NET Core (local sign-in callback and HTTP utilities) | [dotnet/aspnetcore](https://github.com/dotnet/aspnetcore/blob/main/LICENSE.txt) |
| Microsoft IdentityModel | [AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet](https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/blob/dev/LICENSE.txt) |
| NAudio | [naudio/NAudio](https://github.com/naudio/NAudio/blob/master/license.txt) |
| Vortice.Windows | [amerkoleci/Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/main/LICENSE) |
| SharpGen Runtime (Vortice dependency) | [SharpGenTools/SharpGenTools](https://github.com/SharpGenTools/SharpGenTools/blob/main/LICENSE) |
| C#/WinRT | [microsoft/CsWinRT](https://github.com/microsoft/CsWinRT/blob/master/LICENSE) |

The distribution includes notices and license text supplied with the runtime and dependencies.

## MIT notices for distributed libraries

- NAudio, copyright © Mark Heath 2023.
- Vortice.Windows and Vortice.Mathematics, copyright (c) Amer Koleci and contributors.
- SharpGen Runtime, copyright (c) 2010–2017 Alexandre Mutel, 2017–2023 Jeremy Koritzinsky, 2023–2024 Amer Koleci.
- Microsoft IdentityModel and Microsoft .NET libraries, copyright © Microsoft Corporation. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

OpenChute's optional local speech recognition uses [Whisper.net](https://github.com/sandrohanea/whisper.net) and its [whisper.cpp](https://github.com/ggml-org/whisper.cpp) runtime, both under the MIT license. The Base English Whisper model is downloaded after voice consent and verified against its published content digest. [OpenAI Whisper license](https://github.com/openai/whisper/blob/main/LICENSE).
