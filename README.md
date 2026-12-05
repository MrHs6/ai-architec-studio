# AI Archi-Tec Studio

Windows desktop workspace for architectural design. Studio connects to OpenRouter for conversation and tool calls. Its native connector runs in Rhino and dispatches document operations on the Rhino UI thread. Grasshopper graph operations use the installed Grasshopper SDK.

[Download the current Windows installer](https://github.com/MrHs6/ai-architec-studio/releases/latest) · [Installation and connection guide](https://ai-arch.ir/studio#install)

The Windows installers for Studio 0.8.0 and 0.8.5 were withdrawn after Microsoft Defender detected Expiro. If you ran either installer, close Studio and run a full Defender scan before installing the replacement.

Open an existing document, select Rhino or Grasshopper in Studio and choose **Check connection**. The check reads the active document. Grasshopper also reads the graph context. Build can create and edit geometry, create a 3DM document and export a copy to the Studio Exports folder in Documents. Keep the host application open. Licensing and OpenRouter charges are separate.

Build the Windows installer with the .NET 8 SDK, WiX 5 with its UI extension, Rhino 9 and Revit 2025 SDK assemblies. Run desktop/Package.ps1. The native Rhino 8 build uses McNeel NuGet references. Run desktop/Test-Studio.ps1 for simulated OpenRouter routing checks. Live editing in a licensed Rhino session requires a separate host test.
