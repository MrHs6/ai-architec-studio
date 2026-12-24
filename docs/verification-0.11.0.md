# Studio 0.11.0 · Windows verification record

## Automated coverage

- Windows runner: local setup and key reset, catalog filtering and model IDs, OpenRouter request fixtures, Unicode streaming, view isolation, stable release parsing, damaged chat recovery and draft clearing. The settings test opens the modal and checks the update button. The layout test measures the composer at 410 × 570 and renders a wider workspace.
- MSI smoke test: isolated per-user installation, assembly version, application files, script connectors, Rhino 8 and 9 Yak packages, Revit 2024–2026 add-ins and uninstall. The upgrade test pins the previous MSI digest and checks a history marker and installed scripts after upgrade.
- Blender 4.3.2 on Linux: a background session read selection, unit scale, document and scene. It created a triangular mesh, returned a retry receipt, saved and reopened a Unicode filename, rejected an old document token and replaced the timer. A separate .NET harness sent requests to a running Blender process using the Studio scene transport. The test drives the timer callback directly.
- Standalone Ruby 3.3 and Python fixtures check the SketchUp and 3ds Max script protocols with simulated APIs. They do not prove compatibility with a host installation or with extension policies.
- The release lookup uses the public GitHub API. Update checks never send an OpenRouter key, execute an MSI or force an upgrade.

Run the script checks from the repository root in an isolated test directory with the corresponding runtime installed.

```sh
blender --background --factory-startup --python-exit-code 1 --python desktop-tests/BlenderSmoke.py
python desktop-tests/MaxFixture.py
ruby desktop-tests/SketchUpFixture.rb
```

## Manual checks outstanding

Use copies of files and record the edition, observed result and first failure. Never include a key or client drawing in a report.

| Surface | Check | Expected result |
| --- | --- | --- |
| SketchUp | Close the app, install the bridge, restart and select a group in a saved model. Check the context and make a copy. | Correct document and selection, inch units, nonempty copy, original unchanged. |
| 3ds Max | Install for the chosen edition, restart, select a box and inspect it. Reset the scene and inspect again. | Correct units, dimensions and active scene. A previous edit token cannot modify the new scene. |
| Blender for Windows | Launch from Studio, change files, then recheck the selected version. | One active bridge, correct file and unit scale. |
| Rhino and Revit | Verify the installed package in each supported edition. Open a sample document and switch views. | The reported document matches the chosen host. Verify graph results separately before saving. |
| Chat | Submit a prompt, type a second draft before the response, and interrupt a follow-up. | The next draft survives. A failed question without dispatched tools can be edited. Check tool receipts before retrying any write. |
| Upgrade | Compare checksums, close the launcher, run the MSI with normal UI and reopen a saved conversation. | Existing history opens. Update any installed script bridge that Studio identifies as stale. |

The MSI is unsigned. Provider tests use fixtures. There was no paid model call or commercial host certification for this release. Existing compatibility warnings concern older rebar APIs in Revit 2026 and file opening / detail scaling in Rhino. Recheck these calls when changing SDKs.
