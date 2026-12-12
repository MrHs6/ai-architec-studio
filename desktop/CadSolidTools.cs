using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using static Studio.CadSelection;

namespace Studio;

internal static class CadSolidTools
{
    internal static bool Handles(string tool) =>
        tool is "extrude_selected_profile" or "revolve_selected_profile" or "combine_selected_solids";

    internal static void AddTools(JsonArray tools)
    {
        var str = new { type = "string" };
        var number = new { type = "number" };
        var point = new { type = "array", minItems = 3, maxItems = 3, items = number };
        void Add(string name, string description, object parameters)
        {
            var props = Wire.Node(parameters).AsObject();
            props["document_id"] = Wire.Node(str);
            tools.Add(Wire.Node(new { name, description, inputSchema = new { type = "object",
                properties = props, required = props.Select(p => p.Key).ToArray(), additionalProperties = false } }));
        }
        Add("extrude_selected_profile",
            "Extrude a selected circle, closed lightweight polyline, ellipse or region into an editable solid. Inspect selection first, pass its exact handle and height in drawing units. Leaves the source profile in place.",
            new { handle = str, height = number, taper_degrees = number });
        Add("revolve_selected_profile",
            "Revolve a selected closed planar profile into an editable solid. Inspect selection first. Specify the axis origin and a second WCS point on the axis, and the sweep in degrees. Leaves the source profile in place.",
            new { handle = str, axis_origin = point, axis_point = point, angle_degrees = number });
        Add("combine_selected_solids",
            "Union, intersect or subtract exactly two selected model-space solids. Inspect selection first and pass both handles. For subtract, the first is the base and the second is the cutter. Keeps both original solids.",
            new { first_handle = str, second_handle = str, operation = new { type = "string", @enum = new[] { "union", "intersection", "subtract" } } });
    }

    internal static JsonNode Run(object document, string tool, JsonNode args)
    {
        dynamic doc = document;
        if (Convert.ToInt32(doc.GetVariable("CMDACTIVE")) != 0)
            throw new InvalidOperationException("Finish the current AutoCAD command before applying changes.");
        long model = Convert.ToInt64(doc.ModelSpace.ObjectID);
        var temporary = new List<object>();
        dynamic? result = null;
        doc.StartUndoMark();
        try
        {
            if (tool == "combine_selected_solids")
            {
                object[] selection = LiveSelection(doc);
                var first = Field(args, "first_handle");
                var second = Field(args, "second_handle");
                if (selection.Length != 2 || string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Select exactly two distinct solids.");
                var solids = selection.ToDictionary(e => (string)((dynamic)e).Handle, StringComparer.OrdinalIgnoreCase);
                if (!solids.TryGetValue(first, out var firstSolid) || !solids.TryGetValue(second, out var secondSolid))
                    throw new ArgumentException("The selected solids changed. Inspect the active selection again.");
                foreach (dynamic solid in selection)
                    if ((string)solid.ObjectName != "AcDb3dSolid" || Convert.ToInt64(solid.OwnerID) != model)
                        throw new ArgumentException("Select two model-space 3D solids.");
                var operation = Field(args, "operation") switch
                {
                    "union" => 0, "intersection" => 1, "subtract" => 2,
                    _ => throw new ArgumentException("Choose union, intersection or subtract.")
                };
                result = ((dynamic)firstSolid).Copy();
                dynamic operand = ((dynamic)secondSolid).Copy();
                temporary.Add(operand);
                result.Boolean(operation, operand);
            }
            else
            {
                dynamic profile = SelectedOne(doc, args);
                if (Convert.ToInt64(profile.OwnerID) != model)
                    throw new ArgumentException("Select a model-space profile.");
                string kind = profile.ObjectName;
                if (kind is not ("AcDbRegion" or "AcDbCircle" or "AcDbEllipse" or "AcDbPolyline") ||
                    (kind is "AcDbPolyline" or "AcDbEllipse") && !(bool)profile.Closed)
                    throw new ArgumentException("Select a closed planar profile or region.");

                dynamic region = profile;
                if (kind != "AcDbRegion")
                {
                    var regions = (Array)doc.ModelSpace.AddRegion(DispatchArray(new object[] { profile }));
                    temporary.AddRange(regions.Cast<object>());
                    if (temporary.Count != 1)
                        throw new ArgumentException("The profile must form a single region.");
                    region = temporary[0];
                }

                if (tool == "extrude_selected_profile")
                {
                    var height = Number(args, "height");
                    var taper = Number(args, "taper_degrees");
                    if (height == 0 || Math.Abs(taper) >= 90)
                        throw new ArgumentException("Use a nonzero height and a taper between -90 and 90 degrees.");
                    result = doc.ModelSpace.AddExtrudedSolid(region, height, taper * Math.PI / 180);
                }
                else
                {
                    var origin = WindowsAutomation.Point(args["axis_origin"]);
                    var point = WindowsAutomation.Point(args["axis_point"]);
                    var axis = point.Select((coordinate, i) => coordinate - origin[i]).ToArray();
                    var angle = Positive(args, "angle_degrees");
                    if (axis.Any(v => !double.IsFinite(v)) || axis.All(v => v == 0) || angle > 360)
                        throw new ArgumentException("Use a valid axis and a sweep up to 360 degrees.");
                    result = doc.ModelSpace.AddRevolvedSolid(region, origin, axis, angle * Math.PI / 180);
                }
            }

            var volume = (double)result.Volume;
            if (!double.IsFinite(volume) || volume <= 0)
                throw new InvalidOperationException("AutoCAD did not produce a solid with positive volume.");
            return Result(Describe(result));
        }
        catch
        {
            if (result != null) DeleteIfPresent(result);
            throw;
        }
        finally
        {
            try
            {
                foreach (var item in temporary) DeleteIfPresent(item);
            }
            finally { doc.EndUndoMark(); }
        }
    }

    private static void DeleteIfPresent(dynamic entity)
    {
        try { entity.Delete(); }
        catch (COMException) { } // A native Boolean can consume its transient operand.
    }
}
