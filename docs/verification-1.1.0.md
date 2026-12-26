# AI Archi-Tec Studio 1.1.0 · Windows release

## Deliverables

Submit the ZIP containing AIArchiTecStudio.bundle for the standard Autodesk installer route. The separate x64 MSI is a per-user desktop installer for direct distribution. It does not install the Marketplace ribbon or request elevation. Do not upload it as a custom Marketplace installer.

The publisher registration, trade compliance review and Autodesk review are handled in the Marketplace process. The distributed MSI and Marketplace binaries are unsigned. The packaging script can sign all first-party executable modules with a valid code-signing certificate and the /tr RFC 3161 timestamp service. Use current product screenshots from this release when updating the listing. Replace older screenshots showing host logos.

## Build

Use PowerShell on x64 Windows with .NET SDK 11.0.101 or newer, WiX 5.0.2 with the matching UI extension and local Revit API reference directories. Each directory must contain RevitAPI.dll and RevitAPIUI.dll. For this build, 2025 used Autodesk.Revit.SDK 2025.0.2.419, 2026 used the installed SDK and 2027 used the NuGet repository-signed Revit_All_Main_Versions_API_x64 2027.2.0 reference package. Autodesk host DLLs are excluded from the bundle. The direct MSI also includes a legacy Revit 2024 adapter.

```powershell
dotnet run --project desktop-tests -c Release -- --connections
dotnet run --project desktop-tests -c Release -- --onboarding "$env:TEMP"
dotnet run --project desktop-tests -c Release -- --layout "$env:TEMP/StudioLayout.png"
./desktop/Package.ps1 -Marketplace -RevitSdkDirectories @($revit2024, $revit2025, $revit2026, $revit2027)
```

The general Windows CI builds the direct MSI. The optional Marketplace build needs all three modern Revit reference directories and builds two AutoCAD ribbon adapters. AutoCAD 2025/26 and Revit 2025/26 load the .NET 8 host adapters. For 2027 the adapters target .NET 10. The self-contained Studio process uses .NET 11.0.1. Install host updates through the vendors. Do not replace the hosts' own runtimes.

## Changes and evidence

- The desktop version and both ribbon entry points use 1.1.0. The independent Rhino bridge retains its existing version.
- Studio uses original color-coded workflow pictograms across the entire app list and connection tiles. AutoCAD uses the AIARCHITEC command, a ribbon button and tooltip-scoped F1 handling. Revit uses SetContextualHelp on the Open Studio button. Both help pages are included in the bundle.
- The previous Windows runtime was replaced. The .NET 11 native compression binary reports zlib-ng 2.2.5. The optional Windows PDB reader still contained zlib 1.2.13, so release builds without debug symbols omit it from the runtime assets. Studio has no direct dependency on that reader. The Marketplace payload excludes the legacy net48 adapter. WebView2 SDK is now 1.0.4443.33.
- The email's generic .NET 2.1, 6 and 8 findings did not identify filenames. No exact per-file mapping or clean Autodesk scan is claimed. NuGet reported no vulnerable packages in the restored dependency graphs for the desktop, acceptance tests, AutoCAD, Revit and Rhino projects. This does not cover every host version, native code or the Autodesk scanner.
- Revit 2027 compilation exposed a removed rebar API. The new API uses BarTerminationsData for the two affected no-hook operations. Existing host targets retain the former overload. Verify on a disposable structural test model before relying on output.
- Existing connection tests passed before changes. After changes, connection, onboarding and WPF layout tests passed. The added test checks the outgoing HTTP message with synthetic PDF and image bytes and six text/code references. It verifies removal, duplicate rejection, ninth-file rejection, total size, malformed PDF, binary metadata and saved history. No real API key or customer data was used. WPF tests exercise removal and clearing all eight items at 410 × 570.
- The unpacked ZIP passed marketplace/Verify.ps1 for the five module paths and versions, manifests, help, brand, runtime and selected legacy files. MSI decompilation confirmed the product version and all staged app file hashes were present. Host-reference MSB3277 and obsolete Rhino method warnings remain.

## Manual acceptance still required

1. Use a disposable Windows profile. Close existing Studio processes. Check for an earlier Studio.RevitYYYY.addin user registration before testing the bundle to avoid duplicate AddInId registration. Keep backups. Do not install both distribution channels together for this test.
2. Install the standard bundle in an Autodesk ApplicationPlugins folder on a test machine. Open AutoCAD and a blank DWG. Hover over AI Archi-Tec → Workspace → Open Studio and press F1. Confirm AutoCAD.html opens. Test the ribbon, AIARCHITEC and Check connection. Verify F1 still works on other commands.
3. In Revit open a test project. Hover over Add-Ins → AI Archi-Tec → Open Studio and press F1. Confirm Revit.html opens. Click the button and verify the active document. Repeat on 2025, 2026 and 2027 for both products.
4. In Chat, select a vision-capable model and use non-sensitive files. Try multi-select and file drop with one PDF, one PNG, Python, C#, JSON, CSV, Markdown and AutoLISP. Verify content from each. Check retry after a provider rejection. Test the current view as one of the eight references. For text files the excerpt limit is 48,000 characters per file. Binary attachments other than supported formats share only name and size.
5. On an isolated runner, run desktop-tests/InstallerSmoke.ps1 for the direct MSI install, 0.11.0 upgrade, history retention and uninstall. This test is intentionally restricted to hosted Windows runners. Check the standard Autodesk installer separately when supplied by the review team.
