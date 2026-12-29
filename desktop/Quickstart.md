# AI Archi-Tec Studio for Windows x64

## Appearance

Open **… → Studio settings → Appearance**. Select **Light**, **Dark** or **System** (default) to follow the Windows app theme. Changes apply immediately and are remembered for this Windows user.

1. Install the MSI and launch **AI Archi-Tec Studio** from Start.
2. Read the terms and select **I accept the terms and continue**. Acceptance is stored for your Windows user. No Studio account, website approval or subscription is required.
3. Enter your own [OpenRouter API key](https://openrouter.ai/settings/keys). Choose whether to remember it with Windows user protection. Select **Verify key and choose models**.
4. Choose Chat and Build models, then select **Confirm models and open Studio**. Use the launcher or Ctrl+Alt+Space to toggle the workspace.

Under **Studio settings**, use **Forget and change OpenRouter key** to start key setup again. The **Web workspace** opens ai-arch.ir separately and may have its own sign-in. On upgrade from a website-linked version, enter the key again. Earlier account-specific histories remain separate.

Choose a Chat model and a Build model from up to 12 recommendations per mode, with up to three models each from OpenAI, Anthropic, Google and DeepSeek when available. Choose **Browse all models** to search the models available to your OpenRouter key, or enter an exact model ID. Build requires tool calling. Select **Confirm models** to save both choices. Select or drop up to eight references per message (30 MB combined). Remove individual items or clear the list before sending. Studio archives originals locally and sends PDFs, images and the first 48,000 characters per supported text or source file. Code is read as text. For DWG and DXF, Studio requests an inventory from the Rhino bridge. Other binary formats share only their name and size. Reattach images and PDFs when resuming a saved chat. Image references require a vision-capable model. OpenRouter charges the account associated with the key.

Open a document, select its application and edition, and use **Check connection**. Install the native connector and restart the host if prompted. Open **Connection guide** in the Studio header or launcher menu for per-application instructions. [Connection guide](https://ai-arch.ir/studio#connect)

Use **History** in the Studio header to reopen and continue a saved conversation. Changing applications keeps the current conversation and draft visible. Your Windows user folder stores conversations under `%LOCALAPPDATA%\AIArchiTec\History`. Drag the grip on the left edge of the floating launcher to move it. Studio restores its position when it reopens.

Open the source DWG in AutoCAD and the target model in Rhino. Select **AutoCAD + Rhino** in Applications, then use Build to transfer the current selection or plan curves from specified layers and continue modeling in Rhino. Studio converts known drawing units and returns the imported Rhino object IDs. For a drawing with unspecified units, include the units in your request.

## Rhino and Grasshopper

Open Studio and Rhino under the same Windows account with standard permissions. Select the installed Rhino edition, choose **Install bridge**, and restart Rhino if it was open. Open a Rhino document and choose **Check connection**. For Grasshopper, open a definition in Rhino before checking the connection. Rhino needs an active license or evaluation for a live document session.

Use **Chat** to discuss the active model. When the bridge responds, Studio sends a fresh read-only summary of the document and its available measurements to OpenRouter. Turn on **Include active view in Chat** in the composer, select an image-capable model and send a question to include the current view. Rhino supplies a native viewport image. Other compatible hosts supply the verified document window when Windows can render it. Studio uses the document summary if the image is unavailable. Use **Live** to switch to the current document in its host application. Use **Build** to request an edit and review its receipt. Voice input transcribes a recording through OpenRouter into your draft.

In Rhino Build, ask for a SubD box or convert a selected mesh to SubD. You can refine a copy, convert it to Brep or mesh, assign a named PBR material, and render the current model camera to PNG. An A3 layout can have up to three locked orthographic details at a specified scale. Ask for the sheet numbers and projections you want, then export one or more layouts to PDF. In Grasshopper, bake geometry into Rhino before asking Build to document or render it.

## Windows updates

Use **Studio settings → Check for updates** to check the official GitHub release. When a new installer is offered, download it, compare the SHA-256 with the release checksum, then save your files and choose **Exit Studio** on the launcher. Closing the workspace alone only hides it. Run the new MSI as the same Windows user. Back up your local History folder before upgrading.

## Blender

Open Blender from Studio to load its connector for this session. For an existing session, use **Applications → Connector files** in Studio. In Blender’s Scripting workspace, open the bundled **StudioScene.py** in the Text Editor and run it. Do not enable automatic execution for unrelated files. Choose the matching Blender version and check the connection. Confirm the file, scene, selected object names and unit scale before building. Opening a different file invalidates the previous edit token. Read the scene again.

## SketchUp and 3ds Max

Save your work and close the host first. Select the installed edition in Studio and choose **Install bridge** when offered. Reopen that edition, and choose **Check connection** after a model opens. SketchUp uses the edition's Ruby plugin folder. 3ds Max loads the connector from the edition's user startup scripts folder and requires its bundled Python 3 and Qt components.

For a failed check, inspect SketchUp Extension Manager or the 3ds Max MAXScript Listener for startup errors. Keep your normal extension security settings. Previous Studio builds were tested with SketchUp 2024 and 3ds Max 2024. The 0.11.0 tests for these two hosts use simulated APIs. SketchUp reports model and object bounds in inches and volumes for sampled solid groups or components. 3ds Max reports sampled object bounds in its system units. An edition needs the host APIs used by the connector, so test older editions with **Check connection** before building on a project.

### Revit and AutoCAD Build tools in 0.8.7

In Connections, install the matching Revit bridge while Revit is closed. Reopen the project and check the connection. Studio exposes the previous six tools when the loaded bridge is older.

In Revit you can search native commands by name (including Dynamo and DynamoPlayer), find elements and types, read or set writable parameters, create an extruded solid footprint, and export a printable view or sheet to PDF or DWG. For project information use element_id "project"; for the active view use "active". A queued native command may open a dialog or request picks. Check the host before reporting completion.

Ask Studio to inspect a local .dyn file or an installed English Dynamo sample. It can write a manual-run copy with a changed supported published number, string or boolean input. Ask Build to run the graph in the active Revit project. Studio uses the installed Dynamo engine and writes evaluated output port values and node issues to dynamo-result.json in your Documents/AI Archi-Tec/Exports folder. Confirm your local graph in Revit. You can then ask Build to export a view or sheet to PDF or DWG.

In AutoCAD, inspect the current selection or page through model space, locate handles, assign layers, create outlines from XY vertices, inspect layouts, change drawing variables, or open a listed native command. Export model-space entities to DWG or DXF, or plot the active layout to PDF using its page setup and the DWG To PDF configuration. New exports are written under Documents/AI Archi-Tec/Exports and the receipt includes the file path.

Build can also create a native Revit floor from a footprint and level, switch views, and add AutoCAD dimensions, annotations, solid boxes and references to existing local block definitions.

### Revit 2026 workflows in Studio 0.8.8

- In Build, ask for a rectangular Generic Model family and give its width, depth and height in metres. Studio validates that the geometry flexes in both Standard and Large types and returns an RFA. The English metric Generic Model template must be installed. Studio can also load a local RFA in the current project and report its available types.
- Ask for a section through a straight wall, a sheet name and number, a scale, and a title block already loaded in the project. Studio takes the cut at the middle of the wall, places the view on the new sheet, and exports a PDF. Use an unused sheet number.
- Ask to run a graph with specific published inputs. Studio can override several Number, String and Boolean inputs in a single run, verify the output report, and then export a requested view. The graph folder must be writable for the temporary run copy and relative dependencies must be available. Review the graph and confirm the local file when prompted.
- Build can inspect and duplicate a basic wall type with a changed layer thickness, place loaded door and window types on a host wall, build a straight single-run stair between two levels, add levels and grids, focus model elements in the active view and export IFC. Ask to find a view or sheet by name to switch document tabs. Ribbon commands run in the current Revit context and can still prompt for input.

### Revit 2026 workflows in Studio 0.8.9

- Create a wall-hosted single-leaf door or fixed glazing window from the English metric family templates. Enter width, height and thickness in metres. Studio verifies the two generated types, then saves a new RFA. Use Load RFA and place its type in a wall to add it to the active model.
- Create a switchback stair between two levels with two straight runs, a rectangular landing, and a loaded railing type. Studio reports the run, landing and hosted railing IDs.
- Select an existing stair, one of its runs or a landing, then ask Build to add railings to the selected stair. Studio can use the project default railing type. A stair that already has railings returns the existing IDs.
- Use the dedicated category inventory tools to inspect instances, types or the active view. Inventory operations are read-only and use paginated results.

### Revit 2026 selection edits in Studio 0.9.0

- Select one wall, door, window or stair in Revit. A selected stair run or landing identifies its parent stair. In Build, ask for the dimensions or details to change and the output you need. Studio reads the selection and checks that it still matches at the time of the edit or export.
- Set length on a straight wall, unconnected wall height, base offset, one compound layer thickness or instance comments and mark. Inspect the compound layers to identify the layer index first.
- Set supported door or window dimensions, glazing or leaf thickness where exposed, and window sill height. Type-level edits use a copy of the selected type for that one opening. Stair edits support run width and instance comments and mark. Revit can reject geometry constrained by the model.
- Export the selected object with its current dimensions as JSON, or export an isolated 3D PDF or DWG with the JSON report. Revit removes the temporary export view after creating the file.

The Structure tools create a native concrete slab, beam or column from loaded project content and verify that Revit accepts it as a reinforcement host. Select a host to inspect its reinforcement. Place straight bars from explicitly specified endpoints and a bar type. The check verifies the centerline is inside the host; reinforcement design, cover verification and code checks are separate engineering tasks.

The Systems tools list types present in the project and create straight duct, pipe, conduit and cable tray segments. Ducts and pipes need an applicable loaded system type. These operations create individual segments with optional cross-section sizes.

For editable external families, select a loaded instance to inspect its family types and parameters. Request an RFA copy with revised type values or a new type. Revit applies only editable type parameters and uses the family document's units unless you supply explicit units. The revised file is saved separately from the family currently loaded in the project.

Rectangular parametric RFA creation also supports the English metric Furniture and Casework templates.

### Revit reinforcement in Studio 0.9.1

Select one rectangular concrete member with no existing reinforcement. In Build, specify the clear cover, loaded bar types, and intended spacing or face counts. The beam and column tools create longitudinal bars and closed rectangular stirrup sets. The rectangular slab tool creates orthogonal bars on both faces. This workflow models the specified arrangement, including Revit’s bar lengths and quantities. It does not determine structural requirements, anchorage, splice lengths or code compliance.

With the same host selected, export the returned reinforcement batch. Studio creates a 3D view, sections or a plan, two native sheets, a batch-filtered Revit bar schedule, a combined PDF, and a CSV. Use a loaded title block and a free sheet number. A smaller drawing scale may be needed on smaller sheets. The installer includes dedicated bridges for Revit 2024, 2025 and 2026.

### AutoCAD selection and drawing workflows in Studio 0.9.2

In Build, refer to the current AutoCAD selection for an edit. Studio reads the entity handles and checks the selection again before changing or exporting it. Set supported line lengths, arc and circle radii, polyline vertices and widths, text and dimension labels, table cells, block attributes, layers and entity styles. Native transform, offset, array and hatch operations also use the verified selection. The command catalog lists additional AutoCAD commands that can prompt for picks or options.

Create reusable plan blocks for doors, windows and straight stairs, or rectangular blocks with attributes. Changing an inserted block attribute changes that reference. Changing the definition default applies to future insertions. The MEP drawing tool creates 2D routes on discipline layers.

To draft reinforcement, select a rectangular lightweight polyline in the WCS XY plane and supply drawing-unit inputs. For a beam or column, the first edge is the long axis in elevation and the section width is required. Slabs get two orthogonal drawings for the top and bottom mats. Studio adds a native drawing table and returns a CSV of geometric centerline lengths plus a group for isolated export. The drawings do not determine detailing requirements, bend allowances, splices or code compliance.

Use selected-object or detail-group export to obtain isolated DWG, DXF and PDF. For PDF, Studio plots a temporary drawing using AutoCAD's DWG To PDF configuration. AutoCAD may display a viewer prompt when that configuration is set to open the result.
