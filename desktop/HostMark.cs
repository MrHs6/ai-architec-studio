using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace Studio;

internal static class HostMark
{
    // Original Studio pictograms describe each application's workflow.
    // The palette and proportions are identical whether the host is installed or not.
    private sealed record Mark(string Background, string Ink, string Geometry);
    private static readonly Dictionary<string, Mark> Marks = new()
    {
        ["Rhino"] = new("#111116", "#F2F1F4", "M3,17 Q5,6 12,7 Q15,1 19,5 L21,10 17,13 13,12 9,20 5,20 Z M8,14 L14,9"),
        ["Revit"] = new("#233C57", "#A9D6FF", "M4,20 V8 L12,3 20,8 V20 Z M4,8 L12,12 20,8 M12,12 V20 M7,15 H9 M15,15 H17"),
        ["Grasshopper"] = new("#243E32", "#A6E5B0", "M5,3 A2,2 0 1 0 5,7 A2,2 0 1 0 5,3 M19,10 A2,2 0 1 0 19,14 A2,2 0 1 0 19,10 M6,17 A2,2 0 1 0 6,21 A2,2 0 1 0 6,17 M7,5 C15,5 12,12 17,12 M8,19 C15,19 12,12 17,12"),
        ["AutoCAD"] = new("#49282D", "#FF9DA5", "M3,19 L4,5 20,4 V19 Z M4,5 L20,19 M4,19 L20,4 M8,8 H12 V12 H8 Z"),
        ["3ds Max"] = new("#1E3C40", "#8FE0DA", "M12,3 L21,8 18,19 6,19 3,8 Z M3,8 L12,12 21,8 M12,3 V12 L6,19 M12,12 L18,19"),
        ["SketchUp"] = new("#24394F", "#91C9FF", "M3,7 L12,2 21,7 V17 L12,22 3,17 Z M3,7 L12,12 21,7 M12,12 V22"),
        ["Archicad"] = new("#34334E", "#C0BAFF", "M3,20 V11 L12,4 21,11 V20 H3 M8,20 V13 H16 V20 M12,4 V1"),
        ["Blender"] = new("#4A3425", "#FFB278", "M12,4 A8,8 0 1 1 12,20 A8,8 0 1 1 12,4 M12,8 A4,4 0 1 1 12,16 A4,4 0 1 1 12,8 M3,3 L7,7"),
        ["Photoshop"] = new("#233B53", "#8FCDFF", "M4,5 H20 V19 H4 Z M5,16 L10,11 13,14 16,10 20,14 M15,8 H16"),
        ["Illustrator"] = new("#49362A", "#FFD099", "M5,20 L12,3 19,20 M8,14 H16 M4,21 H20"),
        ["InDesign"] = new("#4C2B3C", "#FFABCD", "M5,3 H19 V21 H5 Z M8,7 H16 M8,10 H16 M8,13 H11 M8,16 H11 M13,13 H16 V17 H13 Z"),
        ["FreeCAD"] = new("#303B4C", "#B6D1F6", "M3,5 H21 V10 H8 V20 H3 Z M12,13 H21 V20 H12 Z"),
        ["Maya"] = new("#263F3C", "#9CE0CB", "M3,19 L7,5 12,14 17,5 21,19 M7,5 L17,5 M3,19 H21 M12,14 V19"),
        ["Both"] = new("#333146", "#BBD8FF", "M3,8 H20 M16,4 L20,8 16,12 M21,16 H4 M8,12 L4,16 8,20"),
        [Workspace.CadRhino] = new("#402D40", "#F6B1C6", "M3,8 H20 M16,4 L20,8 16,12 M21,16 H4 M8,12 L4,16 8,20")
    };

    internal static FrameworkElement Draw(string name, double size = 32)
    {
        var mark = Marks[name];
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * .25),
            Background = BrushOf(mark.Background),
            BorderBrush = BrushOf(mark.Ink), BorderThickness = new Thickness(.6),
            Child = new ShapePath
            {
                Data = Geometry.Parse(mark.Geometry), Stroke = BrushOf(mark.Ink),
                StrokeThickness = 1.6, Stretch = Stretch.Uniform, Width = size * .60, Height = size * .60,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
    }

    private static Brush BrushOf(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;
}
