# AI Archi-Tec Studio

**The open-source Windows desktop application of the AI Archi-Tec architecture platform.** Created by [Hasan Sharif Askari](https://github.com/MrHs6), architectural designer and founder of [AI Archi-Tec](https://ai-arch.ir/).

[Download Studio 1.2.0 for Windows x64](https://github.com/MrHs6/ai-architec-studio/releases/download/v1.2.0/AI-Archi-Tec-Studio-1.2.0-x64.msi) · [Release and checksum](https://github.com/MrHs6/ai-architec-studio/releases/tag/v1.2.0) · [Connector guide](desktop/Quickstart.md) · [1.1.0 test archive](docs/verification-1.1.0.md) · [راهنمای فارسی](README.fa.md) · [MIT license](LICENSE.md)

**Appearance in Studio 1.2.0** — Open **… → Studio settings → Appearance**. Use **System** to follow the Windows app theme, or select **Light** or **Dark**. Studio applies your choice immediately and remembers it on this device.

| Light | Dark |
| --- | --- |
| ![Studio Light](docs/Workspace-Light.png) | ![Studio Dark](docs/Workspace-Dark.png) |

Studio connects AI models to live drawings, models and parametric definitions in the design applications you already use. Chat inspects the active document and selection. Build runs supported operations in the host, such as editing Rhino geometry, creating Revit families and sheets, running a Dynamo graph or exporting an AutoCAD layout. Keep the same conversation while switching applications, or transfer selected AutoCAD plan curves into Rhino and continue modeling there.

**All desktop features are available without an AI Archi-Tec account or subscription.** You supply your own OpenRouter API key. Model usage can cost money. You need your own installed applications and any licenses they require. The optional web workspace has separate access rules.

## Studio in pictures

| Chat and Build | App connections |
| --- | --- |
| ![Studio Chat and Build controls](docs/launch/chat-and-build.jpg) | ![Studio application selection](docs/launch/app-connections.jpg) |

## Update Studio for Windows

From 0.10.0, use the MSI link above once. Starting with 0.11.0 choose **More workspace actions → Studio settings → Check for updates**. Studio contacts the public GitHub release feed only when asked. A newer stable release with a matching Windows x64 MSI offers a download in your browser. Check the release checksum and use **Exit Studio** in the floating launcher before installing. The button never runs an installer for you.

**After upgrading**, save your work and close SketchUp and 3ds Max. Select the corresponding edition in Studio and use **Install bridge** if offered. Restart the host and verify a practice file. Blender users should start a fresh session with the updated script. [Connector instructions](desktop/Quickstart.md)

This release targets Windows x64. The earlier [macOS 0.10.0 downloads](https://github.com/MrHs6/ai-architec-studio/releases/tag/v0.10.0) remain on their original release.

## Install on Windows

1. Download the **.msi** and **SHA256SUMS.txt** from the release above. The source archives are for developers. The installer targets Windows x64, includes the desktop runtime and installs for the current Windows user.
2. In PowerShell, from the download folder, run the following command and compare the hash with SHA256SUMS.txt. The MSI is unsigned. Stop if the values differ.

   ```powershell
   Get-FileHash .\AI-Archi-Tec-Studio-1.2.0-x64.msi -Algorithm SHA256
   ```

3. Close Studio and your design applications, run the installer, then launch **AI Archi-Tec Studio** from Start. Read the welcome screen and select **I accept the terms and continue**. Closing this window exits setup.
4. Create a key in [OpenRouter settings](https://openrouter.ai/settings/keys). Set a spending limit appropriate for your work. Enter the key in Studio and select **Verify key and choose models**. Keep the key out of prompts, screenshots and issues.
5. Pick a **Chat** model and a **Build** model with tool calling. Use **Browse all models** to search. Select **Confirm models and open Studio**. Press **Ctrl+Alt+Space** or click the floating launcher to show the panel.

![Choose OpenRouter models for Chat and Build](docs/03-models.png)

**Upgrading** — Enter your key again after upgrading from the website-linked edition. Earlier account-specific credentials and histories stay separate. The Windows installers for 0.8.0 and 0.8.5 were withdrawn after Microsoft Defender detected Expiro. If you ran either installer, close Studio and run a full Defender scan before upgrading.

## Try a first project

![Select a host application and check its connection](docs/02-connections.png)

Open a copy of a project, choose **Applications**, select the host and edition, and click **Check connection**. If prompted, install the matching bridge, restart that application, reopen the file and check again. Run both apps as the same Windows user with matching permissions.

| Workflow | Example request | What to check |
| --- | --- | --- |
| Chat | “Summarize the active document, selection and units. Flag any missing measurements.” | Compare the summary with the open file. Chat is for discussion and inspection. |
| Build in AutoCAD | “Create a layer named Concept-Study.” | Inspect the layer list. Build can change real documents. |
| Build in Revit | “List the levels and identify the active view.” | Review the returned names before requesting an edit or export. |
| Cross-application | “Transfer only the selected AutoCAD plan curves into the open Rhino model.” | Select **AutoCAD + Rhino**, open both files and check units and imported objects. |

![Example of checking a curve in Chat and extruding it in Build](docs/04-workflow.png)

Use **Live** to bring the host forward. **History** reopens local conversations. Select **Web workspace** to visit the platform when you want it. The site may ask you to sign in independently. The desktop app uses OpenRouter directly for model requests and local connectors for host operations.

### Worked example: AutoCAD to Rhino

Using Studio 0.10.0, we transferred the perimeter, walls, courtyard, and glazing of a small pavilion from AutoCAD 2026 to Rhino 9, leaving the site reference frame out. The transfer produced 16 editable Rhino curves (11 closed and 5 open), converted millimeters to meters, and preserved the original AutoCAD layer names as curve metadata. We checked the 12.000 × 8.400 m perimeter and every transferred vertex against the source DWG.

This test ran the transfer tool directly, without an AI prompt. [Read the full walkthrough on the McNeel Forum](https://discourse.mcneel.com/t/ai-archi-tec-studio-an-open-source-autocad-to-rhino-workflow/225846).

## Application connections

| Applications | Connection and setup |
| --- | --- |
| AutoCAD, Photoshop, Illustrator, InDesign | Windows automation. Launch the desktop application and open a document before checking the connection. Available operations vary by host. |
| Revit | Close Revit and install the matching add-in from Studio. The release build targets 2024, 2025 and 2026. Reopen a project. |
| Blender, FreeCAD, Maya | Start the detected application from Studio to load its script or macro, then open a scene. |
| SketchUp, 3ds Max | Install the bridge for the selected edition and restart the host. |
| Archicad | Open a project with its local JSON interface available. |
| Rhino, Grasshopper | Install the matching native bridge for Rhino 8 or 9. Open a model and, for graph operations, a definition. |

Connector coverage varies by version. A successful build tests packaging and simulated routing. Check a live file before relying on an operation. See the [detailed workflows and export instructions](desktop/Quickstart.md).

## Data and troubleshooting

- **[Desktop privacy policy](PRIVACY.md)** — Prompts, document context, tool results and supported attachments may go to OpenRouter and its model providers. Enable **Include active view in Chat** only for views you can share and choose a vision model. Review generated work before saving or exporting.
- **Local storage** — History is under `%LOCALAPPDATA%\AIArchiTec\History`. Acceptance, model choices and the optional remembered key use Windows user protection under `%LOCALAPPDATA%\AIArchiTec\Studio Preview\Preferences\LocalStudio`. Use **Studio settings → Forget and change OpenRouter key** to reset the key.
- **Key or model errors** — Check network access, key validity, credit and model permissions. Choose a tool-capable Build model. For a failed connection, close duplicate sessions, check the selected edition and reinstall its bridge. Some applications prompt for permission or require a restart.
- **Web view** — The embedded site requires Microsoft Edge WebView2 Runtime. You can also visit [ai-arch.ir](https://ai-arch.ir/) in a browser.

## Build from source

On Windows with the .NET 11 SDK (11.0.101 or later), clone this repository and run PowerShell from its root.

```powershell
git clone https://github.com/MrHs6/ai-architec-studio.git
Set-Location ai-architec-studio
dotnet run --project desktop-tests/Studio.Acceptance.csproj -c Release -- --connections
dotnet run --project desktop/Studio.csproj -c Release
```

The desktop-only run does not package native bridges. For the MSI, install WiX 5.0.2 with WixToolset.UI.wixext 5.0.2, then run `./desktop/Package.ps1`. Provide local Revit SDK folders via `-RevitSdkDirectories`. The [Windows workflow](.github/workflows/studio-windows.yml) shows exact SDK versions, verification and packaging commands. Outputs go to `outputs/`.

The source includes the [desktop and script connectors](desktop), [shared project inventory](shared), [Revit add-in](revit-plugin), [native modeling bridge](studio-rhino-native) and [acceptance tests](desktop-tests).

## Feedback and license

Star the repository to support the project. [Report an issue](https://github.com/MrHs6/ai-architec-studio/issues/new) with your Studio version, host edition, steps and expected result. Remove credentials and private project data. Pull requests are welcome. For questions or workflow feedback, [contact Hasan on LinkedIn](https://www.linkedin.com/in/hasan-sharif-askari-8a0589238/).

Copyright © 2026 Hasan Sharif Askari. Studio source is available under the [MIT License](LICENSE.md). External services, SDKs, dependencies and host applications retain their respective terms.
