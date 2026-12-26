using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

public sealed partial class DesktopConnection
{
    private sealed class RebarPlan
    {
        public RebarPlan(RebarBarType type, RebarStyle style, XYZ normal, IList<Curve> curves, int quantity = 1, double spacing = 0)
        {
            Type = type;
            Style = style;
            Normal = normal;
            Curves = curves;
            Quantity = quantity;
            Spacing = spacing;
        }
        public RebarBarType Type { get; }
        public RebarStyle Style { get; }
        public XYZ Normal { get; }
        public IList<Curve> Curves { get; }
        public int Quantity { get; }
        public double Spacing { get; }
    }

    private static Element SelectedConcreteHost(UIDocument ui, JsonElement args)
    {
        var ids = ui.Selection.GetElementIds();
        if (ids.Count != 1) throw new ArgumentException("Select exactly one concrete beam, column or slab.");
        var host = ui.Document.GetElement(ids.Single());
        if (host.UniqueId != Text(args, "element_id"))
            throw new ArgumentException("The selected reinforcement host changed. Inspect it again.");
        if (host.Category?.BuiltInCategory is not (BuiltInCategory.OST_Floors or BuiltInCategory.OST_StructuralFraming or BuiltInCategory.OST_StructuralColumns) ||
            !RebarHostData.IsValidHost(host))
            throw new ArgumentException("Choose a concrete structural beam, column or slab that can host rebar.");
        return host;
    }

    private static (Transform Frame, XYZ Size, Solid Solid) RectangularConcrete(Element host)
    {
        var category = host.Category.BuiltInCategory;
        XYZ x;
        XYZ z;
        if (category == BuiltInCategory.OST_StructuralFraming)
        {
            if ((host.Location as LocationCurve)?.Curve is not Line line || Math.Abs(line.Direction.Z) > 0.00001)
                throw new ArgumentException("Choose a straight horizontal beam.");
            z = line.Direction;
            x = XYZ.BasisZ.CrossProduct(z).Normalize();
        }
        else
        {
            z = XYZ.BasisZ;
            x = XYZ.BasisX;
            if (host is FamilyInstance column)
            {
                var transform = column.GetTransform();
                if (Math.Abs(transform.BasisZ.Z) < 0.99999)
                    throw new ArgumentException("Choose a vertical column.");
                x = new XYZ(transform.BasisX.X, transform.BasisX.Y, 0).Normalize();
            }
        }
        var orientation = Transform.Identity;
        orientation.BasisX = x;
        orientation.BasisY = z.CrossProduct(x);
        orientation.BasisZ = z;
        var inverse = orientation.Inverse;
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
        var solids = HostSolids(host.get_Geometry(options)).OrderByDescending(s => s.Volume).ToArray();
        if (solids.Length != 1) throw new ArgumentException("The concrete host needs one solid rectangular body.");
        var solid = solids[0];
        var points = solid.Edges.Cast<Edge>().SelectMany(edge => edge.Tessellate()).Select(inverse.OfPoint).ToArray();
        var min = new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z));
        var max = new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z));
        var size = max - min;
        var volume = size.X * size.Y * size.Z;
        if (volume <= 0 || Math.Abs(solid.Volume - volume) > volume * 0.005)
            throw new ArgumentException("This workflow needs a rectangular member without openings or cutbacks.");
        orientation.Origin = orientation.OfPoint(min);
        return (orientation, size, solid);
    }

    private static void AddRebarMark(Rebar bar, string batch)
    {
        var parameter = bar.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
        if (parameter == null || parameter.IsReadOnly || !parameter.Set(batch))
            throw new InvalidOperationException("Revit could not label the bar for the host schedule.");
    }

    private static int BayCount(double extent, double maximumSpacing)
    {
        if (extent <= 0) throw new ArgumentException("Cover and bar diameters leave no room for the reinforcement.");
        var intervals = Math.Ceiling(extent / maximumSpacing);
        if (intervals > 999) throw new ArgumentException("This input would create more than 1000 bars in one set.");
        return Math.Max(1, (int)intervals);
    }

    private static object ReinforceSelected(UIDocument ui, JsonElement args, bool isSlab)
    {
        var host = SelectedConcreteHost(ui, args);
        var doc = ui.Document;
        if ((host is Floor) != isSlab) throw new ArgumentException("The reinforcement layout does not match the selected host.");
        using var hostData = RebarHostData.GetRebarHostData(host);
        if (hostData.GetRebarsInHost().Count > 0)
            throw new ArgumentException("This host already has reinforcement. Use a host without bars for this full layout.");
        var frame = RectangularConcrete(host);
        var size = frame.Size;
        var cover = PositiveLength(args, "cover_m");
        RebarBarType Bar(string property) => Resolve(doc, Text(args, property)) as RebarBarType
            ?? throw new ArgumentException("Choose a loaded rebar type.");
        var primary = Bar("primary_bar_type_id");
        XYZ Point(double x, double y, double z) => frame.Frame.OfPoint(new XYZ(x, y, z));
        var plans = new List<RebarPlan>();
        void LineSet(RebarBarType type, XYZ a, XYZ b, XYZ normal, int count = 1, double spacing = 0) =>
            plans.Add(new RebarPlan(type, RebarStyle.Standard, normal, new List<Curve> { Line.CreateBound(a, b) }, count, spacing));

        if (isSlab)
        {
            var secondary = Bar("secondary_bar_type_id");
            var primaryInset = cover + primary.BarModelDiameter / 2;
            var secondaryInset = cover + secondary.BarModelDiameter / 2;
            var faceOffset = cover + primary.BarModelDiameter + secondary.BarModelDiameter / 2;
            if (2 * (faceOffset + secondary.BarModelDiameter / 2) >= size.Z)
                throw new ArgumentException("There is insufficient slab thickness for the specified top and bottom layers.");
            var primarySpan = size.Y - 2 * primaryInset;
            var secondarySpan = size.X - 2 * secondaryInset;
            var p = BayCount(primarySpan, PositiveLength(args, "primary_spacing_m"));
            var s = BayCount(secondarySpan, PositiveLength(args, "secondary_spacing_m"));
            foreach (var top in new[] { false, true })
            {
                var a = top ? size.Z - primaryInset : primaryInset;
                var b = top ? size.Z - faceOffset : faceOffset;
                LineSet(primary, Point(primaryInset, primaryInset, a), Point(size.X - primaryInset, primaryInset, a),
                    frame.Frame.BasisY, p + 1, primarySpan / p);
                LineSet(secondary, Point(secondaryInset, secondaryInset, b), Point(secondaryInset, size.Y - secondaryInset, b),
                    frame.Frame.BasisX, s + 1, secondarySpan / s);
            }
        }
        else
        {
            var tie = Bar("tie_bar_type_id");
            var tieInset = cover + tie.BarModelDiameter / 2;
            var mainInset = cover + tie.BarModelDiameter + primary.BarModelDiameter / 2;
            if (2 * mainInset >= Math.Min(size.X, Math.Min(size.Y, size.Z)))
                throw new ArgumentException("Insufficient section size for cover and bar diameters.");
            var countX = args.GetProperty("bars_each_x_face").GetInt32();
            var countY = args.GetProperty("bars_each_y_face").GetInt32();
            if (countX is < 2 or > 20 || countY is < 2 or > 20)
                throw new ArgumentException("Each face needs a count from 2 to 20, including its corner bars.");
            double Along(double sizeInDirection, int index, int count) =>
                mainInset + (sizeInDirection - 2 * mainInset) * index / (count - 1);
            void Main(double x, double y) => LineSet(primary, Point(x, y, mainInset), Point(x, y, size.Z - mainInset), frame.Frame.BasisX);
            for (var index = 0; index < countX; index++)
            {
                Main(Along(size.X, index, countX), mainInset);
                Main(Along(size.X, index, countX), size.Y - mainInset);
            }
            for (var index = 1; index < countY - 1; index++)
            {
                Main(mainInset, Along(size.Y, index, countY));
                Main(size.X - mainInset, Along(size.Y, index, countY));
            }
            var span = size.Z - 2 * tieInset;
            var stations = BayCount(span, PositiveLength(args, "tie_spacing_m"));
            var corners = new[] { Point(tieInset, tieInset, tieInset), Point(size.X - tieInset, tieInset, tieInset),
                Point(size.X - tieInset, size.Y - tieInset, tieInset), Point(tieInset, size.Y - tieInset, tieInset) };
            var loop = Enumerable.Range(0, 4).Select(i => (Curve)Line.CreateBound(corners[i], corners[(i + 1) % 4])).ToList();
            plans.Add(new RebarPlan(tie, RebarStyle.StirrupTie, frame.Frame.BasisZ, loop, stations + 1, span / stations));
        }

        using var intersectionOptions = new SolidCurveIntersectionOptions();
        foreach (var plan in plans)
        {
            var translation = Transform.CreateTranslation(plan.Normal * (plan.Quantity - 1) * plan.Spacing);
            foreach (var curve in plan.Curves.Concat(plan.Curves.Select(c => c.CreateTransformed(translation))))
            {
                using var result = frame.Solid.IntersectWithCurve(curve, intersectionOptions);
                if (result.SegmentCount != 1 || Math.Abs(result.GetCurveSegment(0).Length - curve.Length) > 0.0001)
                    throw new ArgumentException("A bar centerline leaves the concrete. Check member geometry and layout inputs.");
            }
        }

        var batch = "AT-" + Guid.NewGuid().ToString("N").Substring(0, 10);
        var created = new List<Rebar>();
        using var transaction = new Transaction(doc, "Studio · Reinforce selected concrete host");
        transaction.Start();
        transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetFailuresPreprocessor(new SwitchbackFailures()).SetClearAfterRollback(true));
        foreach (var plan in plans)
        {
#if NET10_0_OR_GREATER
            using var ends = new BarTerminationsData(doc);
            var bar = Rebar.CreateFromCurves(doc, plan.Style, plan.Type, host, plan.Normal, plan.Curves, ends, true, true)
#else
            var bar = Rebar.CreateFromCurves(doc, plan.Style, plan.Type, null, null, host, plan.Normal,
                plan.Curves, RebarHookOrientation.Left, RebarHookOrientation.Left, true, true)
#endif
                ?? throw new InvalidOperationException("Revit could not make a compatible bar shape.");
            if (plan.Quantity > 1)
            {
                using var layout = bar.GetShapeDrivenAccessor();
                layout.SetLayoutAsNumberWithSpacing(plan.Quantity, plan.Spacing, true, true, true);
            }
            AddRebarMark(bar, batch);
            doc.Regenerate();
            if (bar.GetHostId() != host.Id || bar.Quantity != plan.Quantity)
                throw new InvalidOperationException("The installed Revit build returned an unexpected host or bar quantity.");
            created.Add(bar);
        }
        Commit(transaction);
        return new { element_id = host.UniqueId, batch, bars = created.Select((bar, index) => new {
            id = bar.UniqueId, quantity = bar.Quantity, style = plans[index].Style.ToString()
        }).ToArray(), total_quantity = created.Sum(bar => bar.Quantity) };
    }
}
