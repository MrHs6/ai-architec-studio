using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Studio;

public sealed class Appearance : INotifyPropertyChanged
{
    internal enum Mode { System, Light, Dark }
    static readonly Dictionary<string,(int Light,int Dark)> Palette = new()
    {
        ["BrandTile"] = (0x674D84, 0x332849),
        ["Ink"] = (0x211C27, 0xF4F3F8),
        ["Muted"] = (0x665E72, 0xB4AFC1),
        ["Edge"] = (0xD6CBE3, 0x3F394E),
        ["SoftEdge"] = (0xE6DFEC, 0x292732),
        ["FocusEdge"] = (0x644098, 0xB9A3FF),
        ["ControlFill"] = (0xFFFCFA, 0x17171C),
        ["ChipFill"] = (0xF3EFF7, 0x212028),
        ["Canvas"] = (0xFBF9F6, 0x0A0A0C),
        ["Mist"] = (0xF8F5F6, 0x101014),
        ["Glow"] = (0xE5DBF4, 0x221F31),
        ["Header"] = (0xFFFCFA, 0x111115),
        ["HeaderEnd"] = (0xF8F4FB, 0x17161F),
        ["Panel"] = (0xFFFDFA, 0x19181F),
        ["PanelEnd"] = (0xFAF7FC, 0x111115),
        ["PanelMid"] = (0xFFFCFA, 0x14141A),
        ["Host"] = (0xF1ECF5, 0x22202E),
        ["HostMid"] = (0xFAF7FC, 0x17171F),
        ["HostEnd"] = (0xEAE2F7, 0x2A253C),
        ["Sheet"] = (0xFFFCFA, 0x1C1B23),
        ["SheetEnd"] = (0xF7F3FA, 0x111115),
        ["AccentStart"] = (0x7147A4, 0xB5A2FA),
        ["AccentEnd"] = (0x533781, 0x9580E7),
        ["OnAccent"] = (0xFFFFFF, 0x171123),
        ["AccentBorder"] = (0x62408F, 0xBCAAF6),
        ["Hover"] = (0xEDE6F7, 0x312C40),
        ["Pressed"] = (0xE0D4F1, 0x493966),
        ["Selected"] = (0xE7DDF5, 0x38304D),
        ["SelectionEdge"] = (0xB89FD7, 0x756392),
        ["Selection"] = (0xB49BD8, 0x866BBC),
        ["ScrollTrack"] = (0xF3EFF5, 0x121217),
        ["Thumb"] = (0xA69AB4, 0x615873),
        ["ThumbHot"] = (0x786194, 0x9D90B5),
        ["Success"] = (0x176449, 0xA1E5C9),
        ["SuccessFill"] = (0xE3F5ED, 0x183029),
        ["SuccessEdge"] = (0x92C8B3, 0x386050),
        ["Idle"] = (0x756780, 0x948DA3),
        ["Failure"] = (0xA42742, 0xFFA9B9),
        ["Link"] = (0x603D91, 0xCEB7FF),
    };

    public static Appearance Current { get; internal set; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    internal Mode Choice { get; private set; }
    internal bool Dark { get; private set; }
    readonly string file;
    readonly Dictionary<string,SolidColorBrush> brushes = new();

    internal Appearance(string? directory = null)
    {
        file = Path.Combine(directory ?? DesktopCredentialStore.Folder, "appearance.txt");
        try
        {
            if (Enum.TryParse<Mode>(File.ReadAllText(file), out var value) && Enum.IsDefined(value))
                Choice = value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Dark = Resolve(Choice);
    }

    static bool Resolve(Mode mode)
    {
        if (mode != Mode.System) return mode == Mode.Dark;
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    public Color this[string name]
    {
        get
        {
            var pair = Palette[name];
            var rgb = Dark ? pair.Dark : pair.Light;
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
    }

    internal static Brush Paint(string name)
    {
        if (!Current.brushes.TryGetValue(name, out var brush))
        {
            brush = new SolidColorBrush();
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding("[" + name + "]") { Source = Current });
            Current.brushes.Add(name, brush);
        }
        return brush;
    }

    internal void FollowWindows(Application app)
    {
        void Changed(object sender, UserPreferenceChangedEventArgs args)
        {
            app.Dispatcher.InvokeAsync(() => { if (Choice == Mode.System) Apply(Mode.System); });
        }
        SystemEvents.UserPreferenceChanged += Changed;
        app.Exit += (_, _) => SystemEvents.UserPreferenceChanged -= Changed;
    }

    internal void Apply(Mode mode)
    {
        Choice = mode;
        Dark = Resolve(mode);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        foreach (Window window in Application.Current.Windows)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero && !window.AllowsTransparency) StudioWindow.DarkCaption(hwnd);
        }
    }

    internal void AddPicker(StackPanel panel)
    {
        var label = new TextBlock { Text = "Appearance", FontWeight = FontWeights.SemiBold, Margin = new Thickness(2,4,0,6) };
        var picker = new ComboBox { Name="AppearanceMode", MinHeight=36, ItemsSource=new[]{"System · Follow Windows","Light","Dark"}, SelectedIndex=(int)Choice };
        System.Windows.Automation.AutomationProperties.SetName(picker, "Appearance");
        var note = new TextBlock { Visibility=Visibility.Collapsed, Margin=new Thickness(2,6,2,12), TextWrapping=TextWrapping.Wrap, Foreground=Paint("Muted") };
        picker.SelectionChanged += (_,_) =>
        {
            if (picker.SelectedIndex < 0) return;
            Apply((Mode)picker.SelectedIndex);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, Choice.ToString());
                note.Visibility = Visibility.Collapsed;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                note.Visibility = Visibility.Visible;
                note.Text = "Appearance applied for this session only.";
            }
        };
        panel.Children.Add(label);
        panel.Children.Add(picker);
        panel.Children.Add(note);
    }
}
