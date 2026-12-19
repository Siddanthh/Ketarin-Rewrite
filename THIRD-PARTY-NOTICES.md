# Third-party notices

- Original [Ketarin](https://github.com/canneverbe/Ketarin): Canneverbe Limited and contributors. The upstream GPLv2 license and its artwork restriction are preserved in LICENSE. No legacy restricted icons are included in this source tree.
- Newtonsoft.Json 13.0.4: MIT license, reproduced in licenses/Newtonsoft.Json-LICENSE.md.
- Microsoft.Web.WebView2 SDK 1.0.4370.26: BSD 3-clause terms; see licenses/WebView2-LICENSE.txt and licenses/WebView2-NOTICE.txt, reproduced from the NuGet package. The SDK assemblies and native WebView2 loaders are redistributed; the separately installed WebView2 Evergreen runtime is not bundled and has its own terms.
- .NET and Windows system components are installed separately and are governed by their respective licenses.
- Python, PowerShell 7, OpenSSH, 7-Zip and Megatools are optional external tools, not bundled in the clean source archive or default release ZIP. Their respective upstream licenses apply when installed.

The replacement desktop and CLI application icons were supplied by the project maintainer with Claude-assisted design. Their sources are Ketarin.Desktop/Assets/ketarin.svg and Ketarin.Cli/Assets/ketarin-cli.svg; scripts/generate-icon.py can optionally regenerate either ICO using Inkscape (--target desktop or --target cli; not required for building or running Ketarin).
