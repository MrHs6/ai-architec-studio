using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
namespace ArchiTec.Revit;

public sealed partial class DesktopConnection
{
    private static object ReinforcementDrawings(UIDocument ui, JsonElement args)
    {
        var host = SelectedConcreteHost(ui, args);
        var doc = ui.Document;
        var batch = Text(args, "batch");
        using var hostData = RebarHostData.GetRebarHostData(host);
        var bars = hostData.GetRebarsInHost()
            .Where(bar => bar.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() == batch).ToArray();
        if (batch.Length == 0 || bars.Length == 0)
            throw new ArgumentException("Choose the reinforced host and its batch from the reinforcement receipt.");
        var title = Text(args, "sheet_name");
        var number = Text(args, "sheet_number");
        var scale = args.GetProperty("scale").GetInt32();
        if (scale is < 1 or > 1000) throw new ArgumentException("Use a valid drawing scale denominator.");
        var titleBlock = Resolve(doc, Text(args, "title_block_type_id")) as FamilySymbol;
        if (titleBlock?.Category?.BuiltInCategory != BuiltInCategory.OST_TitleBlocks)
            throw new ArgumentException("Choose a loaded title block type.");
        var frame = RectangularConcrete(host);
        var local = frame.Frame;
        var size = frame.Size;
        var viewTypes = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().ToArray();
        var sectionType = viewTypes.FirstOrDefault(t => t.ViewFamily == ViewFamily.Section);
        var isoType = viewTypes.FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
        if (sectionType == null || isoType == null) throw new ArgumentException("The project needs 3D and section view types.");
        var folder = NewExportDirectory();

        using var group = new TransactionGroup(doc, "Studio · Reinforcement drawing set");
        group.Start();
        ViewSheet drawing;
        ViewSheet listing;
        ViewSchedule schedule;
        using (var transaction = new Transaction(doc, "Create scoped views, sheets and schedules"))
        {
            transaction.Start();
            var iso = View3D.CreateIsometric(doc, isoType.Id);
            iso.Name = title + " — 3D — " + number;
            var center = local.OfPoint(size / 2);

            var pad = Metres(0.10);
            var isoBox = new BoundingBoxXYZ { Transform = local, Min = new XYZ(-pad, -pad, -pad), Max = size + new XYZ(pad, pad, pad) };
            iso.SetSectionBox(isoBox);

            var eyeDirection = (local.BasisX + local.BasisY + local.BasisZ).Normalize();
            var viewUp = (XYZ.BasisZ - eyeDirection * eyeDirection.DotProduct(XYZ.BasisZ)).Normalize();
            iso.SetOrientation(new ViewOrientation3D(center + eyeDirection * (size.GetLength() + 1), viewUp, -eyeDirection));

            var isBeam = host.Category.BuiltInCategory == BuiltInCategory.OST_StructuralFraming;
            var isSlab = host is Floor;
            ViewSection Cut(string suffix, XYZ direction, XYZ up, double width, double height, double depth)
            {
                var transform = Transform.Identity;
                transform.Origin = center - direction * Math.Min(depth / 4, Metres(0.25));
                transform.BasisX = up.CrossProduct(direction);
                transform.BasisY = up;
                transform.BasisZ = direction;
                var cut = ViewSection.CreateSection(doc, sectionType.Id, new BoundingBoxXYZ {
                    Transform = transform,
                    Min = new XYZ(-width / 2 - pad, -height / 2 - pad, 0),
                    Max = new XYZ(width / 2 + pad, height / 2 + pad, depth / 2 + pad)
                });
                cut.Name = title + " — " + suffix + " — " + number;
                cut.CropBoxVisible = false;
                return cut;
            }
            var section = isBeam
                ? Cut("Cross section", local.BasisZ, XYZ.BasisZ, size.X, size.Y, size.Z)
                : Cut("Section", local.BasisY, XYZ.BasisZ, size.X, size.Z, size.Y);
            var layout = isBeam
                ? Cut("Longitudinal section", local.BasisX, XYZ.BasisZ, size.Z, size.Y, size.X)
                : Cut(isSlab ? "Reinforcement plan" : "Cross section", -local.BasisZ, local.BasisY, size.X, size.Y, size.Z);
            var ids = bars.Select(bar => bar.Id).Append(host.Id).ToList();
            foreach (var view in new View[] { iso, section, layout })
            {
                view.DetailLevel = ViewDetailLevel.Fine;
                view.Scale = scale;
                foreach (var bar in bars) bar.SetUnobscuredInView(view, true);
                view.IsolateElementsTemporary(ids);
                view.ConvertTemporaryHideIsolateToPermanent();
            }

            drawing = ViewSheet.Create(doc, titleBlock.Id);
            drawing.Name = title;
            drawing.SheetNumber = number;
            var outline = drawing.Outline;
            var wide = outline.Max.U - outline.Min.U;
            var tall = outline.Max.V - outline.Min.V;
            Viewport Place(View view, double x, double y) => Viewport.Create(doc, drawing.Id, view.Id,
                new XYZ(outline.Min.U + wide * x, outline.Min.V + tall * y, 0));
            var ports = new[] { Place(iso, 0.26, 0.66), Place(section, 0.63, 0.66), Place(layout, 0.44, 0.28) };
            doc.Regenerate();
            var boxes = ports.Select(viewport => viewport.GetBoxOutline()).ToArray();
            bool Within(Outline box) => box.MinimumPoint.X >= outline.Min.U && box.MaximumPoint.X <= outline.Max.U &&
                box.MinimumPoint.Y >= outline.Min.V && box.MaximumPoint.Y <= outline.Max.V;
            bool Overlap(Outline a, Outline b) => a.MinimumPoint.X < b.MaximumPoint.X && a.MaximumPoint.X > b.MinimumPoint.X &&
                a.MinimumPoint.Y < b.MaximumPoint.Y && a.MaximumPoint.Y > b.MinimumPoint.Y;
            if (boxes.Any(box => !Within(box)) || Overlap(boxes[0], boxes[1]) || Overlap(boxes[0], boxes[2]) || Overlap(boxes[1], boxes[2]))
                throw new ArgumentException("The drawing views do not fit. Choose a larger sheet or smaller drawing scale.");

            schedule = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_Rebar));
            schedule.Name = title + " — Bar schedule — " + number;
            var definition = schedule.Definition;
            var fields = definition.GetSchedulableFields();
            ScheduleField Field(BuiltInParameter id)
            {
                var wanted = new ElementId(id);
                var field = fields.FirstOrDefault(f => f.ParameterId == wanted);
                return field != null ? definition.AddField(field) : throw new InvalidOperationException("Revit cannot schedule " + id + " in this project.");
            }
            var filter = Field(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            filter.IsHidden = true;
            definition.AddFilter(new ScheduleFilter(filter.FieldId, ScheduleFilterType.Equal, batch));
            Field(BuiltInParameter.REBAR_NUMBER);
            Field(BuiltInParameter.REBAR_SHAPE);
            Field(BuiltInParameter.REBAR_BAR_DIAMETER);
            Field(BuiltInParameter.REBAR_ELEM_QUANTITY_OF_BARS);
            Field(BuiltInParameter.REBAR_ELEM_LENGTH);
            Field(BuiltInParameter.REBAR_ELEM_TOTAL_LENGTH);
            listing = ViewSheet.Create(doc, titleBlock.Id);
            listing.Name = title + " — Bar schedule";
            listing.SheetNumber = number + "-B";
            var listOutline = listing.Outline;
            var table = ScheduleSheetInstance.Create(doc, listing.Id, schedule.Id, new XYZ(
                listOutline.Min.U + (listOutline.Max.U - listOutline.Min.U) * 0.10,
                listOutline.Min.V + (listOutline.Max.V - listOutline.Min.V) * 0.82, 0));
            doc.Regenerate();
            var tableBox = table.get_BoundingBox(listing);
            if (tableBox == null || tableBox.Max.X > listOutline.Max.U || tableBox.Min.Y < listOutline.Min.V)
                throw new ArgumentException("The schedule needs a larger title block.");
            Commit(transaction);
        }

        using var tableOptions = new ViewScheduleExportOptions { Title = false, FieldDelimiter = "," };
        schedule.Export(folder, "Rebar schedule.csv", tableOptions);
        var csv = Path.Combine(folder, "Rebar schedule.csv");
        using var pdfOptions = new PDFExportOptions { Combine = true, FileName = "Reinforcement" };
        var pdf = Path.Combine(folder, "Reinforcement.pdf");
        if (!doc.Export(folder, new[] { drawing.Id, listing.Id }, pdfOptions) ||
            !File.Exists(pdf) || !File.Exists(csv) || new FileInfo(pdf).Length == 0 || new FileInfo(csv).Length == 0)
            throw new IOException("Revit did not produce both reinforcement deliverables.");
        if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit did not commit the drawing set.");
        return new { element_id = host.UniqueId, batch, drawing_sheet = drawing.SheetNumber,
            schedule_sheet = listing.SheetNumber, schedule_id = schedule.UniqueId,
            bar_sets = bars.Length, bar_quantity = bars.Sum(bar => bar.Quantity), pdf, csv };
    }
}
