using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;

namespace Studio;

internal enum LauncherDestination { Workspace, Applications, ModelSettings, Account, WebWorkspace }

public partial class StudioWindow
{
    bool floatingPanelClosing;
    internal bool IsFloatingPanelHiding { get; private set; }

    internal void ConfigureFloatingPanel()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Pin.IsChecked = true;
        Topmost = true;
        Closing += FloatingPanelClosing;
        StateChanged += FloatingPanelStateChanged;
    }

    void FloatingPanelClosing(object? sender, CancelEventArgs e)
    {
        if (floatingPanelClosing) return;
        e.Cancel = true;
        HideFloatingPanel();
    }

    void FloatingPanelStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized || floatingPanelClosing) return;
        CancelPanelMotion();
        Hide();
        WindowState = WindowState.Normal;
    }

    internal void ShowFloatingPanel()
    {
        if (floatingPanelClosing) return;
        double from = IsVisible ? Opacity : 0;
        CancelPanelMotion();
        if (SystemParameters.ClientAreaAnimation)
            BeginAnimation(OpacityProperty, PanelFade(from, 1, 150));
        if (!IsVisible) Show();
    }

    internal void HideFloatingPanel()
    {
        if (floatingPanelClosing || !IsVisible || IsFloatingPanelHiding) return;
        if (!SystemParameters.ClientAreaAnimation)
        {
            CancelPanelMotion();
            Hide();
            return;
        }

        IsFloatingPanelHiding = true;
        var fade = PanelFade(Opacity, 0, 115);
        fade.Completed += (_, _) =>
        {
            if (!IsFloatingPanelHiding || floatingPanelClosing) return;
            Hide();
            CancelPanelMotion();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    static DoubleAnimation PanelFade(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };

    void CancelPanelMotion()
    {
        IsFloatingPanelHiding = false;
        BeginAnimation(OpacityProperty, null);
    }

    internal void SizeFloatingPanel(double width, double height)
    {
        WindowState = WindowState.Normal;
        MinWidth = Math.Min(410, width);
        MinHeight = Math.Min(570, height);
        Width = width;
        Height = height;
    }

    internal void OpenFloatingDestination(LauncherDestination destination)
    {
        if (destination == LauncherDestination.Workspace) return;
        ShowChat();
        Settings.IsExpanded = destination == LauncherDestination.ModelSettings;
        if (destination == LauncherDestination.Applications)
        {
            ConnectPanel.Visibility = Visibility.Visible;
            UpdateSetup();
            ProbeHost.Focus();
        }
        else if (destination == LauncherDestination.Account)
        {
            OpenStudioPage("Studio settings");
        }
    }

    internal void CloseFloatingPanel()
    {
        floatingPanelClosing = true;
        CancelPanelMotion();
        Close();
    }
}
