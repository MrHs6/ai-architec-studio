using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

public sealed partial class DesktopConnection
{
    private static object CreateHostedFamily(UIApplication app, JsonElement args, bool isDoor)
    {
        var name = Text(args, "name");
        if (name.Length is 0 or > 80 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith("."))
            throw new ArgumentException("Choose a valid RFA file name without the extension.");
        var width = PositiveLength(args, "width_m");
        var height = PositiveLength(args, "height_m");
        var thickness = PositiveLength(args, "thickness_m");
        var kind = isDoor ? "Door" : "Window";
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk",
            "RVT " + app.Application.VersionNumber, "Family Templates", "English");
        var path = Path.Combine(root, "Metric " + kind + ".rft");
        if (!File.Exists(path)) throw new FileNotFoundException("Install the English metric " + kind + " family template.", path);
        var doc = app.Application.NewFamilyDocument(path);
        var stage = "open metric template";
        try
        {
            using var transaction = new Transaction(doc, "Studio · Parametric " + kind);
            transaction.Start();
            var manager = doc.FamilyManager;
            var widthParam = manager.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM);
            var heightParam = manager.get_Parameter(BuiltInParameter.FAMILY_HEIGHT_PARAM);
            var thicknessParam = manager.AddParameter(isDoor ? "Leaf Thickness" : "Glazing Thickness",
                GroupTypeId.Geometry, SpecTypeId.Length, false);
            var view = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .First(v => !v.IsTemplate && v.ViewType == ViewType.Elevation && v.Name == "Exterior");
            var planes = new FilteredElementCollector(doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>().ToArray();
            var left = planes.Single(p => p.Name == "Left");
            var right = planes.Single(p => p.Name == "Right");
            var top = isDoor ? planes.Where(p => Math.Abs(p.Normal.Z) > 0.99).OrderByDescending(p => p.GetPlane().Origin.Z).First()
                : planes.Single(p => p.Name == "Head");
            stage = "choose lower reference";
            var bottom = isDoor
                ? doc.FamilyCreate.NewReferencePlane(new XYZ(-2,0,0), new XYZ(2,0,0), XYZ.BasisY, view)
                : planes.Single(p => p.Name == "Sill");
            if (isDoor) bottom.Pinned = true;
            manager.NewType("Standard");
            manager.Set(widthParam, width);
            manager.Set(heightParam, height);
            manager.Set(thicknessParam, thickness);
            doc.Regenerate();

            stage = "create constrained panel";
            var sketch = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(-XYZ.BasisY, XYZ.Zero));
            var x0 = left.GetPlane().Origin.X;
            var x1 = right.GetPlane().Origin.X;
            var z0 = bottom.GetPlane().Origin.Z;
            var z1 = top.GetPlane().Origin.Z;
            var corners = new[] { new XYZ(x0,0,z0), new XYZ(x1,0,z0), new XYZ(x1,0,z1), new XYZ(x0,0,z1) };
            var profile = new CurveArray();
            for (var index = 0; index < corners.Length; index++)
                profile.Append(Line.CreateBound(corners[index], corners[(index + 1) % corners.Length]));
            var outline = new CurveArrArray();
            outline.Append(profile);
            var panel = doc.FamilyCreate.NewExtrusion(true, outline, sketch, thickness);
            manager.AssociateElementParameterToFamilyParameter(panel.get_Parameter(BuiltInParameter.EXTRUSION_END_PARAM), thicknessParam);
            if (!isDoor)
            {
                var glassId = Material.Create(doc, "Studio Clear Glazing");
                var glass = (Material)doc.GetElement(glassId);
                glass.Color = new Color(166, 207, 220);
                glass.Transparency = 78;
                panel.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM).Set(glassId);
            }
            doc.Regenerate();
            foreach (var edge in new[] { (left, -XYZ.BasisX), (right, XYZ.BasisX), (bottom, -XYZ.BasisZ), (top, XYZ.BasisZ) })
            {
                stage = "align panel to " + edge.Item1.Name;
                using var geometryOptions = new Options { ComputeReferences = true };
                var face = panel.get_Geometry(geometryOptions).OfType<Solid>().Where(s => s.Volume > 0)
                    .SelectMany(s => s.Faces.Cast<Face>()).OfType<PlanarFace>()
                    .Single(f => f.FaceNormal.IsAlmostEqualTo(edge.Item2));
                doc.FamilyCreate.NewAlignment(view, edge.Item1.GetReference(), face.Reference);
                doc.Regenerate();
            }
            stage = "flex panel";
            void Check(double x, double z)
            {
                var box = panel.get_BoundingBox(null);
                var actual = box.Max - box.Min;
                if (Math.Abs(actual.X - x) > 0.001 || Math.Abs(actual.Z - z) > 0.001 || Math.Abs(actual.Y - thickness) > 0.001)
                    throw new InvalidOperationException("The generated geometry did not match the type dimensions.");
            }
            Check(width, height);
            manager.NewType("Wide");
            manager.Set(widthParam, width * 1.15);
            manager.Set(heightParam, height * 1.1);
            manager.Set(thicknessParam, thickness);
            doc.Regenerate();
            Check(width * 1.15, height * 1.1);
            manager.CurrentType = manager.Types.Cast<FamilyType>().Single(t => t.Name == "Standard");
            Commit(transaction);
            stage = "save RFA";
            var file = Path.Combine(NewExportDirectory(), name + ".rfa");
            using var options = new SaveAsOptions { OverwriteExistingFile = false };
            doc.SaveAs(file, options);
            return new { path = file, category = kind, hosted = true, types = new[] { "Standard", "Wide" } };
        }
        catch (Exception ex) { throw new InvalidOperationException($"{kind} creation failed at {stage}. {ex.Message}", ex); }
        finally { doc.Close(false); }
    }

    private sealed class SwitchbackFailures : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (var message in accessor.GetFailureMessages())
                if (message.GetFailureDefinitionId() == BuiltInFailures.StairRampFailures.RunIsJoiningLandingWithRiserSoNotchDoesNotWorkWarning)
                    accessor.DeleteWarning(message);
            return accessor.GetFailureMessages().Count == 0 ? FailureProcessingResult.Continue : FailureProcessingResult.ProceedWithRollBack;
        }
    }

    private static object CreateSwitchbackStair(Document doc, JsonElement args)
    {
        var lower = Resolve(doc, Text(args, "base_level_id")) as Level;
        var upper = Resolve(doc, Text(args, "top_level_id")) as Level;
        if (lower == null || upper == null || lower.Elevation >= upper.Elevation)
            throw new ArgumentException("Choose two levels in ascending order.");
        var width = PositiveLength(args, "width_m");
        var landingDepth = PositiveLength(args, "landing_depth_m");
        if (landingDepth < width) throw new ArgumentException("The landing must be at least as deep as the run width.");
        var railingKey = Text(args, "railing_type_id");
        var railing = railingKey.Length == 0 ? null
            : Resolve(doc, railingKey) as RailingType ?? throw new ArgumentException("Choose a loaded railing type.");
        var angle = args.GetProperty("direction_degrees").GetDouble() * Math.PI / 180;
        var start = new XYZ(Metres(args.GetProperty("x_m").GetDouble()), Metres(args.GetProperty("y_m").GetDouble()), lower.Elevation);
        var along = new XYZ(Math.Cos(angle), Math.Sin(angle), 0);
        var side = XYZ.BasisZ.CrossProduct(along);
        using var group = new TransactionGroup(doc, "Studio · Switchback stairs");
        group.Start();
        using var scope = new StairsEditScope(doc, "Studio · Two runs and landing");
        var id = scope.Start(lower.Id, upper.Id);
        var stair = (Stairs)doc.GetElement(id);
        var count = stair.DesiredRisersNumber;
        if (count < 4) throw new ArgumentException("The selected levels need at least four risers for two runs.");
        StairsRun first;
        StairsRun second;
        StairsLanding landing;
        using (var transaction = new Transaction(doc, "Create switchback runs and landing"))
        {
            transaction.Start();
            transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetFailuresPreprocessor(new SwitchbackFailures()).SetClearAfterRollback(true));
            var tread = stair.ActualTreadDepth;
            var firstLength = (count / 2 - 1) * tread;
            var firstEnd = start + along * firstLength;
            first = StairsRun.CreateStraightRun(doc, id, Line.CreateBound(start, firstEnd), StairsRunJustification.Center);
            first.ActualRunWidth = width;
            doc.Regenerate();
            var rise = first.TopElevation;
            var remainder = count - first.ActualRisersNumber;
            var gap = Metres(0.10);
            var secondStart = firstEnd + side * (width + gap) + XYZ.BasisZ * rise;
            second = StairsRun.CreateStraightRun(doc, id,
                Line.CreateBound(secondStart, secondStart - along * ((remainder - 1) * tread)), StairsRunJustification.Center);
            second.ActualRunWidth = width;
            var a = firstEnd - side * (width / 2) + XYZ.BasisZ * rise;
            var b = a + along * landingDepth;
            var c = b + side * (2 * width + gap);
            var d = a + side * (2 * width + gap);
            var perimeter = new CurveLoop();
            foreach (var line in new[] { Line.CreateBound(a,b), Line.CreateBound(b,c), Line.CreateBound(c,d), Line.CreateBound(d,a) })
                perimeter.Append(line);
            landing = StairsLanding.CreateSketchedLanding(doc, id, perimeter, rise);
            doc.Regenerate();
            if (first.ActualRisersNumber + second.ActualRisersNumber != count)
                throw new InvalidOperationException("The two runs do not reach the upper level.");
            Commit(transaction);
        }
        scope.Commit(new SwitchbackFailures());
        if (!stair.IsValidObject) throw new InvalidOperationException("Revit rejected the switchback stair.");
        using (var transaction = new Transaction(doc, "Create hosted railings"))
        {
            transaction.Start();
            var auto = stair.GetAssociatedRailings();
            if (auto.Count > 0) doc.Delete(auto);
            if (railing != null && Railing.Create(doc, id, railing.Id, RailingPlacementPosition.Treads).Count == 0)
                throw new InvalidOperationException("Revit did not create hosted railings.");
            Commit(transaction);
        }
        if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("The stair and railings did not commit.");
        return new { element_id = stair.UniqueId, risers = count, runs = new[] { first.UniqueId, second.UniqueId }, landing_id = landing.UniqueId,
            railings = stair.GetAssociatedRailings().Select(doc.GetElement).Select(e => e.UniqueId).ToArray() };
    }
    private static object AddSelectedStairRailings(UIDocument ui, JsonElement args)
    {
        var doc = ui.Document;
        var selected = ui.Selection.GetElementIds();
        var candidates = selected.Select(doc.GetElement).Select(e => e switch
        {
            Stairs stairs => stairs,
            StairsRun run => run.GetStairs(),
            StairsLanding landing => landing.GetStairs(),
            _ => null
        }).Where(stairs => stairs != null).Select(stairs => stairs!).GroupBy(stairs => stairs.Id).Select(g => g.First()).ToArray();
        if (candidates.Length != 1)
            throw new ArgumentException("Select one stair, run or landing in Revit. The current selection must resolve to one stair.");
        var stair = candidates[0];
        object Receipt(string status) => new { status, element_id = stair.UniqueId,
            railings = stair.GetAssociatedRailings().Select(doc.GetElement).Select(e => e.UniqueId).ToArray() };
        if (stair.GetAssociatedRailings().Count > 0) return Receipt("already_has_railings");

        var key = Text(args, "railing_type_id");
        var type = key.Length == 0
            ? doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.RailingsTypeForStairs)) as RailingType
            : Resolve(doc, key) as RailingType;
        type ??= key.Length == 0 ? new FilteredElementCollector(doc).OfClass(typeof(RailingType)).Cast<RailingType>().FirstOrDefault() : null;
        if (type == null) throw new ArgumentException("Choose a railing type loaded in the project.");
        using var transaction = new Transaction(doc, "Studio · Add railings to selected stair");
        transaction.Start();
        if (Railing.Create(doc, stair.Id, type.Id, RailingPlacementPosition.Treads).Count == 0)
            throw new InvalidOperationException("Revit did not create hosted railings for the selection.");
        Commit(transaction);
        return Receipt("created");
    }
}