using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
namespace Studio;

public partial class StudioWindow
{
    readonly System.Windows.Threading.DispatcherTimer recordingClock=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly Stopwatch recordingTime=new();
    readonly VoiceInput voice=new();
    string AppName=>(Host.SelectedItem as ListBoxItem)?.Tag as string ?? "Rhino";
    string VersionName=>Edition.SelectedItem as string ?? "Automatic";
    static Brush ColorBrush(string hex)=>(Brush)new BrushConverter().ConvertFromString(hex)!;
    void Row(string name,string mark,string color)
    {
        var panel=new StackPanel{Orientation=Orientation.Horizontal};
        var icon=HostInstall.StudioBrand(name) ?? HostSetup.Find(installs,name,"Automatic")?.Icon();
        if(icon!=null)panel.Children.Add(new Image{Source=icon,Width=31,Height=27,Stretch=Stretch.Uniform});
        else panel.Children.Add(HostMark.Draw(name,mark,color));
        panel.Children.Add(new TextBlock{Text=name=="Both"?"Rhino + Revit":name,Margin=new Thickness(9,0,0,0),VerticalAlignment=VerticalAlignment.Center});
        Host.Items.Add(new ListBoxItem{Tag=name,Content=panel});
    }
    bool switching;
    void SelectEdition()
    {
        switching=true;
        var host = AppName == "Grasshopper" ? "Rhino" : AppName;
        var detected = installs.Where(install => install.Name == host && install.Edition.Length > 0)
            .Select(install => install.Edition);
        var known = ApplicationCatalog.Find(AppName)?.Editions ?? [];
        Edition.ItemsSource = new[] { "Automatic" }.Concat(detected).Concat(known)
            .Distinct(StringComparer.Ordinal).ToArray();
        Edition.SelectedIndex=0; switching=false;
        RefreshTarget();
    }
    void VersionChanged(object sender,SelectionChangedEventArgs e){if(!switching && Messages!=null && Edition.SelectedItem!=null)RefreshTarget();}
    void DocsClick(object s,RoutedEventArgs e)
    {
        var uri=ApplicationCatalog.Find(AppName)?.Docs;
        if(uri!=null)OpenLink(uri);
    }
    internal bool TryAddReferences(IEnumerable<ChatReference> files)
    {
        try { references.Add(files); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status.Text = ex.Message;
            return false;
        }
        DisplayAttachment();
        return true;
    }
    void ImageDrag(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = busy ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }
    void ImageDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        if (!busy) TryAddReferences(files.Select(path => new ChatReference(path)));
    }
    void DisplayAttachment()
    {
        ReferenceRows.Children.Clear();
        if (!busy && !voice.Recording) Status.Text = references.Items.Count == 0 ? Target + "  ·  Ready" : "References attached · " + references.Items.Count;
        AttachmentBar.Visibility = references.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FileLabel.Text = $"References {references.Items.Count}/{ChatReferences.Limit} · 30 MB total limit";
        foreach (var item in references.Items)
        {
            var row = new DockPanel();
            var remove = new Button { Content = "×", ToolTip = "Remove " + item.Name, MinWidth = 30 };
            System.Windows.Automation.AutomationProperties.SetName(remove, "Remove " + item.Name);
            remove.Click += (_, _) => { if (!busy) { references.Remove(item); DisplayAttachment(); } };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            if (item.ImageMime != null)
            {
                try
                {
                    using Stream stream = item.View != null ? new MemoryStream(item.View) : File.OpenRead(item.FilePath!);
                    var image = new BitmapImage();
                    image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream; image.DecodePixelWidth = 80; image.EndInit(); image.Freeze();
                    row.Children.Add(new Image { Source = image, Width = 32, Height = 30 });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException) { /* Filename remains visible. */ }
            }
            var label = item.Kind + " · " + item.Name;
            row.Children.Add(new TextBlock { Text = label, ToolTip = label, Margin = new Thickness(6,0,6,0),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            ReferenceRows.Children.Add(row);
        }
    }
    void Shortcuts()
    {
        var panel=new WrapPanel{Tag="welcome",Margin=new Thickness(8,3,0,12)};
        void Draft(string title,string prompt,int mode=0){
            var button=new Button{Content=title+"   →",Style=(Style)FindResource("SecondaryButton"),ToolTip=prompt};
            button.Click+=(_,_)=>{if(!busy){Mode.SelectedIndex=mode;Prompt.Text=prompt;Prompt.Focus();Prompt.CaretIndex=prompt.Length;}};
            panel.Children.Add(button);
        }
        Draft("Inspect selection","Describe the selected elements in my active document.",1);
        if(AppName=="Revit")Draft("Model a wall","Create a 5 m straight wall on the first available level, 3 m high.");
        else if(AppName=="Rhino")Draft("Design a mass","Create a stepped architectural mass with three editable solid volumes.");
        else if(SceneHost.Supports(Target))Draft("Model a pavilion","Create an editable triangular mesh for a folded pavilion roof. Inspect scene units first.");
        else if(WindowsAutomation.Supports(Target))Draft("Create a layer","Inspect my active document and create a layer named Design review.");
        Messages.Children.Add(panel);
    }
    void OpenConnectorFolder(object s,RoutedEventArgs e)
    {
        var folder=Path.Combine(AppContext.BaseDirectory,"Connectors");
        if(Directory.Exists(folder))OpenLink(folder);
        else Status.Text="Connector files are missing. Repair Studio using the Windows installer.";
    }
    void RemoveReference() { references.Clear(); DisplayAttachment(); }
    void RemoveAttachment(object s,RoutedEventArgs e){if(!busy)RemoveReference();}
    async Task Dictate(string path,string key)
    {
        var text=await VoiceInput.Transcribe(path,key);
        Prompt.AppendText((Prompt.Text.Length>0?" ":"")+text);Prompt.CaretIndex=Prompt.Text.Length;Prompt.Focus();
    }
    async void VoiceClick(object s,RoutedEventArgs e)
    {
        if(busy)return;
        var key=apiKey;
        try{
            if(!voice.Recording){voice.Start();recordingTime.Restart();recordingClock.Start();Mic.ToolTip="Stop and transcribe";Mic.Content=new StudioGlyph{Kind="stop"};Status.Text="Recording in Studio · click Stop to transcribe";Host.IsEnabled=Edition.IsEnabled=Settings.IsEnabled=SendButton.IsEnabled=false;return;}
            recordingClock.Stop();recordingTime.Stop();Status.Text="Transcribing with OpenRouter…";string path=voice.Stop();Mic.Content=new StudioGlyph{Kind="mic"};
            try{await Run(()=>Dictate(path,key));}finally{File.Delete(path);}
        }catch(Exception ex){Status.Text=ex.Message;}
        finally{if(!voice.Recording){recordingClock.Stop();Mic.ToolTip="Record dictation";Mic.Content=new StudioGlyph{Kind="mic"};Host.IsEnabled=Edition.IsEnabled=Settings.IsEnabled=SendButton.IsEnabled=true;}}
    }
}
