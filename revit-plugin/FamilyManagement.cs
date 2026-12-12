using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

public sealed partial class DesktopConnection
{
    private static FamilyInstance SelectedFamily(UIDocument ui, JsonElement args)
    {
        var ids = ui.Selection.GetElementIds();
        if (ids.Count != 1 || ui.Document.GetElement(ids.Single()) is not FamilyInstance instance)
            throw new ArgumentException("Select exactly one loaded family instance.");
        if (args.TryGetProperty("element_id", out var key) && key.GetString() != instance.UniqueId)
            throw new ArgumentException("The selected family instance changed.");
        if (!instance.Symbol.Family.IsEditable || instance.Symbol.Family.IsInPlace)
            throw new ArgumentException("The selected instance needs an editable external family.");
        return instance;
    }

    private static object InspectSelectedFamily(UIDocument ui, JsonElement args)
    {
        var instance = SelectedFamily(ui, args);
        var family = instance.Symbol.Family;
        var document = ui.Document.EditFamily(family);
        try
        {
            var manager = document.FamilyManager;
            var selectedType = manager.Types.Cast<FamilyType>().SingleOrDefault(t => t.Name == instance.Symbol.Name);
            return new { element_id = instance.UniqueId, family = family.Name, symbol = instance.Symbol.Name,
                types = manager.Types.Cast<FamilyType>().Select(t => t.Name).ToArray(),
                parameters = manager.GetParameters().Select(p => new { id = p.Id.ToString(), name = p.Definition.Name,
                    storage = p.StorageType.ToString(), units = p.Definition.GetDataType().TypeId, instance = p.IsInstance,
                    editable = !p.IsReadOnly && !p.IsDeterminedByFormula && !p.IsReporting && !p.IsInstance,
                    value = selectedType == null ? null : p.StorageType == StorageType.String ? selectedType.AsString(p) : selectedType.AsValueString(p)
                }).ToArray() };
        }
        finally { document.Close(false); }
    }

    private static object ReviseSelectedFamily(UIDocument ui, JsonElement args)
    {
        _ = Text(args, "element_id");
        var instance = SelectedFamily(ui, args);
        var name = Text(args, "name");
        if (name.Length is 0 or > 80 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith("."))
            throw new ArgumentException("Choose a valid RFA name.");
        var document = ui.Document.EditFamily(instance.Symbol.Family);
        try
        {
            using var transaction = new Transaction(document, "Studio · Revise selected family");
            transaction.Start();
            var manager = document.FamilyManager;
            manager.CurrentType = manager.Types.Cast<FamilyType>().SingleOrDefault(t => t.Name == instance.Symbol.Name)
                ?? throw new ArgumentException("The selected type is missing inside the family.");
            var nextType = Text(args, "new_type_name");
            if (nextType.Length > 0) manager.NewType(nextType);
            var parameters = args.GetProperty("values").EnumerateObject().ToArray();
            if (parameters.Length > 24 || (parameters.Length == 0 && nextType.Length == 0))
                throw new ArgumentException("Provide a new type name or up to 24 parameter overrides.");
            foreach (var value in parameters)
            {
                var p = manager.GetParameters().SingleOrDefault(candidate => candidate.Id.ToString() == value.Name)
                    ?? throw new ArgumentException("Parameter ID not present in the selected family.");
                if (p.IsReadOnly || p.IsDeterminedByFormula || p.IsReporting || p.IsInstance)
                    throw new ArgumentException($"{p.Definition.Name} is not an editable type parameter.");
                var text = value.Value.GetString() ?? throw new ArgumentException("Use a string parameter value.");
                switch (p.StorageType)
                {
                    case StorageType.String: manager.Set(p, text); break;
                    case StorageType.Integer when int.TryParse(text, out var n): manager.Set(p, n); break;
                    case StorageType.Double: manager.SetValueString(p, text); break;
                    default: throw new ArgumentException($"{p.Definition.Name} requires a text, integer or unit-aware number.");
                }
            }
            document.Regenerate();
            Commit(transaction);
            var file = Path.Combine(NewExportDirectory(), name + ".rfa");
            using var options = new SaveAsOptions { OverwriteExistingFile = false };
            document.SaveAs(file, options);
            return new { path = file, source = instance.Symbol.Family.Name, revised_type = manager.CurrentType.Name,
                parameter_count = parameters.Length };
        }
        finally { document.Close(false); }
    }
}
