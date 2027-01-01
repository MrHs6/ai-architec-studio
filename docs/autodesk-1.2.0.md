# AI Archi-Tec Studio 1.2.0 for AutoCAD and Revit

Windows x64, AutoCAD and Revit 2025, 2026 and 2027. The Autodesk review ZIP includes Studio and both launchers. The [desktop release](https://github.com/MrHs6/ai-architec-studio/releases/tag/v1.2.0) is distributed separately.

## Install or upgrade

1. Save your work and close Studio and both hosts. Check for an older Studio bundle or standalone bridge for the same edition. Use its uninstaller or back up and disable the older manual installation to avoid duplicate registrations.
2. For the review ZIP, verify the checksum below. Extract the complete AIArchiTecStudio.bundle folder into %APPDATA%\Autodesk\ApplicationPlugins. Keep PackageContents.xml directly inside the bundle folder. For an Autodesk installer, follow its prompts instead.
3. Restart the host. This review build is unsigned. Follow your organization's software approval policy and keep host security settings enabled.

## Open a test copy

- **AutoCAD** - Open a drawing. Choose AI Archi-Tec > Workspace > Open Studio or run `AIARCHITEC`.
- **Revit** - Open a project. Choose Add-Ins > AI Archi-Tec > Open Studio.

Review the [privacy policy](../PRIVACY.md) before sending project data. Enter your own OpenRouter key in Studio and select models. Provider charges may apply. Build requires a model with tool calling.

Select the host and edition in Studio, then choose **Check connection**. Confirm the active document before continuing. If unavailable, finish active commands, close modal dialogs, check that the add-in is enabled and run both applications under the same Windows account.

## Manual verification checklist

Repeat in each target host and edition. These steps describe checks to perform, not completed host tests.

- Open contextual help with F1 and confirm the correct host instructions appear.
- Select an object and ask Chat to describe it. Confirm the drawing or project remains unchanged.
- In a disposable copy, request a small supported edit in Build and inspect the result.
- In Settings > Appearance, select System, Light or Dark. Restart Studio and verify the preference persists.

[AutoCAD to Rhino example and sample files](https://ai-arch.ir/rhino)

## Review archive

`AI-Archi-Tec-Studio-1.2.0-Autodesk.zip` (72,293,905 bytes)

SHA-256 for the original ZIP before any marketplace repackaging

`0E5DACF6186E073665C6F5EC260813030AD826A59D1C2CDE4E74AA668A4B4410`
