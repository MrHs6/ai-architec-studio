using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(ArchiTec.Cad.Launcher))]
[assembly: CommandClass(typeof(ArchiTec.Cad.Launcher))]
namespace ArchiTec.Cad;

public sealed class Launcher : IExtensionApplication, ICommand
{
    const string TabId = "AIARCHITEC_STUDIO";
    static string Contents => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Launcher).Assembly.Location)!, "..", ".."));
    static string HelpFile => Path.Combine(Contents, "Help", "AutoCAD.html");
    RibbonButton? button;
    RibbonTab? tab;
    bool hovering;

    public void Initialize()
    {
        AcApp.Idle += AddRibbon;
        ComponentManager.ItemInitialized += RibbonReady;
        ComponentManager.ToolTipOpened += OnOpen;
        ComponentManager.ToolTipClosed += OnClose;
        AcApp.PreTranslateMessage += OnKey;
    }

    public void Terminate()
    {
        AcApp.Idle -= AddRibbon;
        ComponentManager.ItemInitialized -= RibbonReady;
        ComponentManager.ToolTipOpened -= OnOpen;
        ComponentManager.ToolTipClosed -= OnClose;
        AcApp.PreTranslateMessage -= OnKey;
        if (tab != null) ComponentManager.Ribbon?.Tabs.Remove(tab);
    }

    void RibbonReady(object? sender, RibbonItemEventArgs e)
    {
        if (ComponentManager.Ribbon == null || ComponentManager.Ribbon.Tabs.Any(t => t.Id == TabId)) return;
        AcApp.Idle -= AddRibbon;
        AcApp.Idle += AddRibbon;
    }

    void AddRibbon(object? sender, EventArgs e)
    {
        var ribbon = ComponentManager.Ribbon;
        if (ribbon == null) return;
        AcApp.Idle -= AddRibbon;
        if (ribbon.Tabs.Any(t => t.Id == TabId)) return;
        var icon = new BitmapImage(new Uri(Path.Combine(Contents, "Studio", "Brand", "logo.png")));
        button = new RibbonButton {
            Id = "AIARCHITEC_OPEN", Text = "Open Studio", ShowText = true, ShowImage = true,
            Image = icon, LargeImage = icon, Size = RibbonItemSize.Large,
            Orientation = System.Windows.Controls.Orientation.Vertical, CommandHandler = this,
            ToolTip = new RibbonToolTip { Title = "AI Archi-Tec Studio",
                Content = "Open Studio to inspect your drawing or request edits. Press F1 for help.",
                IsHelpEnabled = true, HelpSource = new Uri(HelpFile) }
        };
        var source = new RibbonPanelSource { Title = "Workspace" };
        source.Items.Add(button);
        tab = new RibbonTab { Title = "AI Archi-Tec", Id = TabId };
        tab.Panels.Add(new RibbonPanel { Source = source });
        ribbon.Tabs.Add(tab);
    }

    void OnOpen(object? sender, EventArgs args) => hovering = button != null && (sender == button || args is RibbonItemToolTipEventArgs tip && tip.Item == button);
    void OnClose(object? sender, EventArgs args) => hovering = false;

    void OnKey(object? sender, Autodesk.AutoCAD.ApplicationServices.PreTranslateMessageEventArgs e)
    {
        // Only consume F1 while this command's tooltip is visible.
        if (!hovering || e.Message.message != 0x0100 || e.Message.wParam.ToInt32() != 0x70) return;
        e.Handled = true;
        if ((e.Message.lParam.ToInt64() & (1L << 30)) == 0) Open(HelpFile);
    }

    static void Open(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (System.Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { AcApp.ShowAlertDialog("Could not open " + Path.GetFileName(file) + ". Repair the AI Archi-Tec Studio bundle."); }
    }

    [CommandMethod("AIARCHITEC", CommandFlags.Session)]
    public static void Launch() => Open(Path.Combine(Contents, "Studio", "ArchiTecStudio.exe"));
    public void Execute(object? parameter) => Launch();
    public bool CanExecute(object? parameter) => true;
    public event EventHandler? CanExecuteChanged { add {} remove {} }
}
