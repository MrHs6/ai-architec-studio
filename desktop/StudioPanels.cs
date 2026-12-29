using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Studio;

public partial class StudioWindow
{
    void SettingsOpened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != Settings) return;
        TopActions.IsEnabled = WorkspaceRoot.IsEnabled = false;
        ChatModel.Focus();
    }
    void CloseSettings(object sender, RoutedEventArgs e) => Settings.IsExpanded = false;
    void SettingsClosed(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != Settings) return;
        TopActions.IsEnabled = WorkspaceRoot.IsEnabled = true;
        Prompt.Focus();
    }
    void WorkspaceKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (Settings.IsExpanded)
        {
            Settings.IsExpanded = false;
            e.Handled = true;
        }
        else if (HistoryPane.Visibility == Visibility.Visible)
        {
            CloseHistory();
            e.Handled = true;
        }
    }

    static Button PanelAction(string icon, string title, Action? action = null)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new StudioGlyph { Kind = icon });
        line.Children.Add(new TextBlock { Text=title, Margin=new Thickness(12,0,0,0), VerticalAlignment=VerticalAlignment.Center });
        var button = new Button {Content=line, HorizontalContentAlignment=HorizontalAlignment.Left, Padding=new Thickness(12,9,12,9)};
        System.Windows.Automation.AutomationProperties.SetName(button,title);
        if (action != null) button.Click += (_,_) => action();
        return button;
    }

    void AddUpdateControls(Window dialog, StackPanel body)
    {
        var status = new TextBlock { TextWrapping=TextWrapping.Wrap, Foreground=(Brush)FindResource("Muted"),
            Margin=new Thickness(2,5,0,9), Text="Installed · " + StudioUpdate.Installed };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        var lifetime = new CancellationTokenSource();
        dialog.Closed += (_,_) => { lifetime.Cancel(); lifetime.Dispose(); };
        var check = PanelAction("update", "Check for updates");
        check.Name = "CheckStudioUpdate";
        var open = PanelAction("export", "Download Windows installer");
        open.Visibility = Visibility.Collapsed;
        string url = StudioUpdate.Releases;
        void Offer(string label, string destination)
        {
            url = destination;
            open.Content = label;
            System.Windows.Automation.AutomationProperties.SetName(open,label);
            open.Visibility = Visibility.Visible;
        }
        open.Click += (_,_) => OpenLink(url);
        check.Click += async (_,_) =>
        {
            check.IsEnabled = false;
            open.Visibility = Visibility.Collapsed;
            status.Text = "Checking GitHub for a stable Windows release…";
            try
            {
                var latest = await StudioUpdate.Latest(lifetime.Token);
                if (lifetime.IsCancellationRequested) return;
                if (latest.Number > StudioUpdate.Installed)
                {
                    status.Text = $"Version {latest.Number} available. Download the MSI, verify it against SHA256SUMS.txt on GitHub, then use Exit Studio before running the installer.";
                    Offer("Download " + latest.Number + " · Windows x64", latest.Download);
                }
                else status.Text = $"Studio {StudioUpdate.Installed} is up to date.";
            }
            catch (Exception ex)
            {
                if (lifetime.IsCancellationRequested) return;
                System.Diagnostics.Trace.WriteLine(ex.Message);
                status.Text = "Could not confirm the latest Windows installer. Check your connection or browse releases.";
                Offer("View GitHub releases", StudioUpdate.Releases);
            }
            finally { check.IsEnabled = true; }
        };
        body.Children.Add(check);
        body.Children.Add(status);
        body.Children.Add(open);
    }

    void OpenStudioPage(string page)
    {
        var dialog=new Window {Owner=this, Title=page, Width=398, MaxHeight=SystemParameters.WorkArea.Height-40,
            SizeToContent=SizeToContent.Height, ResizeMode=ResizeMode.NoResize, ShowInTaskbar=false, Icon=Icon,
            WindowStartupLocation=WindowStartupLocation.CenterOwner, Background=(Brush)FindResource("WorkspaceBackdrop"), Foreground=Foreground,
            FontFamily=FontFamily, FontSize=13, Resources=new ResourceDictionary {Source=new Uri("/ArchiTecStudio;component/StudioTheme.xaml",UriKind.Relative)}};
        dialog.SourceInitialized += (_,_) => DarkCaption(new WindowInteropHelper(dialog).Handle);
        dialog.PreviewKeyDown += (_,e) => { if(e.Key==System.Windows.Input.Key.Escape) dialog.Close(); };
        var body=new StackPanel {Margin=new Thickness(22)};
        dialog.Content=new ScrollViewer {Content=body, VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var artwork=new Border {Height=74, CornerRadius=new CornerRadius(9), BorderBrush=(Brush)FindResource("Edge"), BorderThickness=new Thickness(1), Background=new ImageBrush(new System.Windows.Media.Imaging.BitmapImage(
            new Uri("pack://application:,,,/ArchiTecStudio;component/Assets/"+(page=="About the studio"?"about.jpg":"hero-wave.jpg")))) {Stretch=Stretch.UniformToFill}};
        if(page!="Studio settings") body.Children.Add(artwork);
        body.Children.Add(new TextBlock {Text=page, FontWeight=FontWeights.SemiBold, FontSize=24, Margin=new Thickness(2,16,0,5)});
        void Detail(string text) => body.Children.Add(new TextBlock {Text=text, TextWrapping=TextWrapping.Wrap, Foreground=(Brush)FindResource("Muted"), Margin=new Thickness(2,0,0,12)});
        void ActionRow(string icon,string label,Action action) =>
            body.Children.Add(PanelAction(icon,label,()=>{dialog.Close();action();}));
        switch(page)
        {
            case "Studio settings":
                Detail("OpenRouter · Verified key");
                Appearance.Current.AddPicker(body);
                AddUpdateControls(dialog,body);
                ActionRow("book","Release notes and checksums",()=>OpenLink(StudioUpdate.Releases));
                ActionRow("link","Application connections",()=>{ShowChat();ConnectPanel.Visibility=Visibility.Visible;UpdateSetup();});
                ActionRow("settings","Model & API settings",()=>{ShowChat();Settings.IsExpanded=true;});
                ActionRow("apps","Open web workspace",()=>PlatformClick(this,new RoutedEventArgs()));
                ActionRow("book","About the studio",()=>OpenStudioPage("About the studio"));
                ActionRow("mail","Contact the developer",()=>OpenStudioPage("Contact"));
                ActionRow("settings", "Forget and change OpenRouter key", () =>
                {
                    try
                    {
                        preferences.ForgetKey();
                        KeyChangeRequested?.Invoke();
                    }
                    catch (Exception ex) { Status.Text = ex.Message; }
                });
                break;
            case "About the studio":
                Detail("Hasan Sharif Askari · Architect and developer");
                Detail("I built AI Archi-Tec to connect architectural design conversations to editable documents. Studio brings the project, its modeling tools and the AI conversation into one workspace.");
                ActionRow("book","Explore AI Archi-Tec",()=>OpenLink("https://ai-arch.ir/home"));
                ActionRow("mail","Contact",()=>OpenStudioPage("Contact"));
                break;
            case "Contact":
                Detail("Contact Hasan about AI Archi-Tec Studio or its application connectors.");
                var email=new TextBox {Text="contact.archtech@gmail.com", IsReadOnly=true, Margin=new Thickness(0,2,0,8)};
                body.Children.Add(email);
                ActionRow("mail","Write an email",()=>OpenLink("mailto:contact.archtech@gmail.com"));
                break;
        }
        dialog.ShowDialog();
    }
}
