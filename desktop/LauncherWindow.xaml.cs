using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Studio;

public partial class LauncherWindow : Window
{
    const int WorkspaceHotKey = 1;
    const uint AltControlNoRepeat = 0x4003;
    const uint VirtualKeySpace = 0x20;
    const int HotKeyMessage = 0x0312;
    const int SettingChangeMessage = 0x001A;
    const int DisplayChangeMessage = 0x007E;
    const int DpiChangeMessage = 0x02E0;
    const uint MoveWithoutActivation = 0x0014;
    const uint KeepSize = 0x0001;
    const uint NearestMonitor = 2;
    const double PanelWidth = 460;
    const double PanelHeight = 800;

    readonly StudioWindow workspace;
    readonly Action exitApplication;
    readonly DispatcherTimer feedbackTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    HwndSource? source;
    IntPtr anchorMonitor;
    bool hotKeyRegistered;
    bool placementQueued;
    bool draggingLauncher;
    NativePoint? savedPosition;
    const string PlacementRegistry=@"HKEY_CURRENT_USER\Software\AIArchiTec\Studio Desktop";
    bool openingWorkspace;
    bool closingShell;
    bool exitRequested;

    internal LauncherWindow(StudioWindow workspace, Action exitApplication)
    {
        InitializeComponent();
        this.workspace = workspace;
        this.exitApplication = exitApplication;
        feedbackTimer.Tick += (_, _) => CloseLauncherFeedback();
        workspace.ConfigureFloatingPanel();
        workspace.IsVisibleChanged += WorkspaceVisibilityChanged;
        workspace.Closed += WorkspaceClosed;
        UpdateWorkspaceButton();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        source = HwndSource.FromHwnd(handle);
        source?.AddHook(WindowMessage);
        hotKeyRegistered = RegisterHotKey(handle, WorkspaceHotKey, AltControlNoRepeat, VirtualKeySpace);
        try
        {
            if(Microsoft.Win32.Registry.GetValue(PlacementRegistry,"LauncherLeft",null) is int x &&
               Microsoft.Win32.Registry.GetValue(PlacementRegistry,"LauncherTop",null) is int y)
            {
                savedPosition=new NativePoint{X=x,Y=y};
                anchorMonitor=MonitorFromPoint(savedPosition.Value,NearestMonitor);
            }
        }
        catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException){ }
        if(savedPosition is null && GetCursorPos(out var cursor))anchorMonitor=MonitorFromPoint(cursor,NearestMonitor);
        PositionLauncher();
        UpdateWorkspaceButton();
        QueuePlacement();
    }

    void DragLauncher(object sender,MouseButtonEventArgs e)
    {
        if(e.LeftButton!=MouseButtonState.Pressed || closingShell)return;
        var handle=new WindowInteropHelper(this).Handle;
        if(!GetWindowRect(handle,out var before))return;
        draggingLauncher=true;
        try { DragMove(); }
        catch(InvalidOperationException){return;}
        finally {draggingLauncher=false;}
        if(!GetWindowRect(handle,out var after) || before.Left==after.Left&&before.Top==after.Top)return;
        anchorMonitor=MonitorFromWindow(handle,NearestMonitor);
        savedPosition=new NativePoint{X=after.Left,Y=after.Top};
        PositionLauncher();
        if(GetWindowRect(handle,out after))
        {
            try
            {
                Microsoft.Win32.Registry.SetValue(PlacementRegistry,"LauncherLeft",after.Left);
                Microsoft.Win32.Registry.SetValue(PlacementRegistry,"LauncherTop",after.Top);
            }
            catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException){ }
        }
        if(workspace.IsVisible)PositionPanel(resize:false);
        e.Handled=true;
    }

    void WorkspaceVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateWorkspaceButton();

    void UpdateWorkspaceButton()
    {
        CloseLauncherFeedback();
        WorkspaceButton.IsChecked = workspace.IsVisible;
        var label = workspace.IsVisible ? "Hide Studio workspace" : "Open Studio workspace";
        var hint = hotKeyRegistered ? label + " · Ctrl+Alt+Space" : label;
        AutomationProperties.SetName(WorkspaceButton, label);
        AutomationProperties.SetHelpText(WorkspaceButton, hint);
        WorkspaceHint.Content = hint;
    }

    async void ToggleWorkspace(object sender, RoutedEventArgs e) => await ToggleWorkspace();

    async Task ToggleWorkspace()
    {
        UpdateWorkspaceButton();
        if (workspace.IsVisible && !workspace.IsFloatingPanelHiding)
        {
            workspace.HideFloatingPanel();
            return;
        }
        await OpenWorkspace(LauncherDestination.Workspace);
    }

    void AnimateLauncherPointer(object sender, MouseEventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation || sender is not ButtonBase button ||
            button.Template.FindName("IconContent", button) is not ContentPresenter icon ||
            icon.RenderTransform is not ScaleTransform scale) return;
        if (scale.IsFrozen) icon.RenderTransform = scale = scale.Clone();
        var transition = new DoubleAnimation(button.IsMouseOver ? 1.07 : 1, TimeSpan.FromMilliseconds(115))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, transition);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, transition);
    }

    void OpenLauncherMenu(object sender, RoutedEventArgs e)
    {
        ShellMenu.PlacementTarget = LauncherMenuButton;
        ShellMenu.IsOpen = true;
    }

    async void OpenApplications(object sender, RoutedEventArgs e) => await OpenWorkspace(LauncherDestination.Applications);
    async void OpenModelSettings(object sender, RoutedEventArgs e) => await OpenWorkspace(LauncherDestination.ModelSettings);
    async void OpenStudioAccount(object sender, RoutedEventArgs e) => await OpenWorkspace(LauncherDestination.Account);
    async void OpenWebWorkspace(object sender, RoutedEventArgs e) => await OpenWorkspace(LauncherDestination.WebWorkspace);

    void OpenConnectionGuide(object sender, RoutedEventArgs e)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(StudioWindow.ConnectionGuideUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ShowLauncherFeedback("Windows could not open the connection guide.");
        }
    }

    async Task OpenWorkspace(LauncherDestination destination)
    {
        if (closingShell || openingWorkspace) return;
        UpdateWorkspaceButton();
        openingWorkspace = true;
        try
        {
            if (!workspace.IsVisible)
            {
                PositionPanel();
                workspace.ShowFloatingPanel();
                PositionPanel();
            }
            else if (workspace.IsFloatingPanelHiding) workspace.ShowFloatingPanel();
            workspace.Activate();
            if (destination == LauncherDestination.WebWorkspace) await workspace.OpenPlatform();
            else workspace.OpenFloatingDestination(destination);
        }
        catch (Exception)
        {
            if (!closingShell) ShowLauncherFeedback("Studio could not open the workspace. Try again.");
        }
        finally { openingWorkspace = false; }
    }

    void ShowLauncherFeedback(string message)
    {
        WorkspaceHint.Content = message;
        AutomationProperties.SetHelpText(WorkspaceButton, message);
        WorkspaceHint.PlacementTarget = WorkspaceButton;
        WorkspaceHint.IsOpen = true;
        feedbackTimer.Start();
    }

    void CloseLauncherFeedback()
    {
        feedbackTimer.Stop();
        WorkspaceHint.IsOpen = false;
    }

    void ExitStudio(object sender, RoutedEventArgs e) => RequestExit();

    void RequestExit()
    {
        if (closingShell || exitRequested) return;
        exitRequested = true;
        exitApplication();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (closingShell) return;
        e.Cancel = true;
        Dispatcher.BeginInvoke(new Action(RequestExit));
    }

    internal void CloseWorkspaceAndLauncher()
    {
        if (closingShell) return;
        closingShell = true;
        try { workspace.CloseFloatingPanel(); }
        finally { Close(); }
    }

    void WorkspaceClosed(object? sender, EventArgs e)
    {
        if (closingShell) return;
        closingShell = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        CloseLauncherFeedback();
        workspace.IsVisibleChanged -= WorkspaceVisibilityChanged;
        workspace.Closed -= WorkspaceClosed;
        if (source != null)
        {
            if (hotKeyRegistered) UnregisterHotKey(source.Handle, WorkspaceHotKey);
            source.RemoveHook(WindowMessage);
        }
        base.OnClosed(e);
    }

    IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == HotKeyMessage && wParam.ToInt32() == WorkspaceHotKey)
        {
            handled = true;
            Dispatcher.BeginInvoke(new Action(() => _ = ToggleWorkspace()));
        }
        else if (message is SettingChangeMessage or DisplayChangeMessage or DpiChangeMessage)
        {
            QueuePlacement();
        }
        return IntPtr.Zero;
    }

    void QueuePlacement()
    {
        if (closingShell || placementQueued || draggingLauncher) return;
        placementQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            placementQueued = false;
            if (closingShell || draggingLauncher) return;
            PositionLauncher();
            if (workspace.IsVisible && workspace.WindowState == WindowState.Normal) PositionPanel(resize: false);
        }));
    }

    bool ReadWorkArea(out NativeRect area)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (anchorMonitor == IntPtr.Zero || !GetMonitorInfo(anchorMonitor, ref info))
        {
            anchorMonitor = MonitorFromWindow(new WindowInteropHelper(this).Handle, NearestMonitor);
            if (anchorMonitor == IntPtr.Zero || !GetMonitorInfo(anchorMonitor, ref info))
            {
                area = default;
                return false;
            }
        }
        area = info.WorkArea;
        return true;
    }

    static int Pixels(double units, double dpiScale) => (int)Math.Round(units * dpiScale);

    void PositionLauncher()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (!ReadWorkArea(out var area) || !GetWindowRect(handle, out var current)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int right = area.Right - Pixels(16, dpi.DpiScaleX);
        int bottom = area.Bottom - Pixels(12, dpi.DpiScaleY);
        int x=Math.Clamp(savedPosition?.X??right-current.Width,area.Left,Math.Max(area.Left,area.Right-current.Width));
        int y=Math.Clamp(savedPosition?.Y??bottom-current.Height,area.Top,Math.Max(area.Top,area.Bottom-current.Height));
        SetWindowPos(handle, IntPtr.Zero, x,y,0,0,MoveWithoutActivation | KeepSize);
    }

    void PositionPanel(bool resize = true)
    {
        var launcherHandle = new WindowInteropHelper(this).Handle;
        if (!ReadWorkArea(out var area) || !GetWindowRect(launcherHandle, out var launcher)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int left = area.Left + Pixels(12, dpi.DpiScaleX);
        int top = area.Top + Pixels(12, dpi.DpiScaleY);
        int right = area.Right - Pixels(16, dpi.DpiScaleX);
        int gap=Pixels(8,dpi.DpiScaleY);
        int bottom=area.Bottom-Pixels(12,dpi.DpiScaleY);
        var workspaceHandle = new WindowInteropHelper(workspace).EnsureHandle();
        var current = GetWindowRect(workspaceHandle, out var bounds);
        int desiredWidth = !resize && current ? bounds.Width : Pixels(PanelWidth, dpi.DpiScaleX);
        int desiredHeight = !resize && current ? bounds.Height : Pixels(PanelHeight, dpi.DpiScaleY);
        int width = Math.Clamp(desiredWidth, 1, Math.Max(1, right - left));
        int height = Math.Clamp(desiredHeight, 1, Math.Max(1, bottom - top));
        int availableAbove=launcher.Top-gap-top,availableBelow=bottom-launcher.Bottom-gap;
        int panelY=availableAbove>=height?launcher.Top-gap-height:
            availableBelow>=height?launcher.Bottom+gap:Math.Clamp(launcher.Top-gap-height,top,bottom-height);
        int panelX=Math.Clamp(launcher.Right-width,left,right-width);
        workspace.SizeFloatingPanel(width / dpi.DpiScaleX, height / dpi.DpiScaleY);
        SetWindowPos(workspaceHandle, IntPtr.Zero,panelX,panelY,
            width, height, MoveWithoutActivation);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect bounds);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
