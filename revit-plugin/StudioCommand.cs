using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

[Transaction(TransactionMode.Manual)]
public sealed class StudioCommand : IExternalCommand
{
    static string Folder => Path.GetDirectoryName(typeof(StudioCommand).Assembly.Location)!;
    static string Studio => Path.GetFullPath(Path.Combine(Folder, "..", "..", ".."));

    internal static void Register(UIControlledApplication app)
    {
        // Only the Marketplace bundle has a co-located manifest and a desktop payload.
        if (!File.Exists(Path.Combine(Folder, "Studio.addin"))) return;
        var panel = app.CreateRibbonPanel("AI Archi-Tec");
        var data = new PushButtonData("AIARCHITEC_OPEN", "Open\nStudio",
            typeof(StudioCommand).Assembly.Location, typeof(StudioCommand).FullName);
        var button = (PushButton)panel.AddItem(data);
        button.ToolTip = "Open AI Archi-Tec Studio to review this model or request edits.";
        button.LargeImage = new BitmapImage(new Uri(Path.Combine(Studio, "Brand", "logo.png")));
        var help = Path.GetFullPath(Path.Combine(Studio, "..", "Help", "Revit.html"));
        button.SetContextualHelp(new ContextualHelp(ContextualHelpType.Url, new Uri(help).AbsoluteUri));
    }

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Studio, "ArchiTecStudio.exe")) { UseShellExecute = true });
            return Result.Succeeded;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            message = "Could not open Studio. Repair the AI Archi-Tec Studio bundle.";
            return Result.Failed;
        }
    }
}
