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
        var icon=HostSetup.Find(installs,name,"Automatic")?.Icon();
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
    static bool IsPdf(string path)=>Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase);
    static string? ImageMime(string path)=>Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png"=>"image/png",".jpg" or ".jpeg"=>"image/jpeg",".webp"=>"image/webp",".gif"=>"image/gif",_=>null
    };
    static bool IsTextReference(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".md" or ".csv" or ".json" or ".tsv" or ".xml" or ".log" or ".yaml" or ".yml" or ".svg" or ".ifc";
    void SetAttachment(string path)
    {
        var file=new FileInfo(path);
        if(!ChatArchive.ValidReference(file)){Status.Text="Choose a reference file up to 30 MB.";return;}
        viewportAttachment=null;attachment=file.FullName;DisplayAttachment();
        Status.Text="Reference attached · "+file.Name;
    }
    void ImageDrag(object sender,DragEventArgs e)
    {
        e.Effects=!busy && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
    }
    void ImageDrop(object sender,DragEventArgs e)
    {
        e.Handled=true;
        if(busy || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length!=1)return;
        SetAttachment(files[0]);
    }
    void DisplayAttachment()
    {
        AttachmentBar.Visibility=Visibility.Collapsed;Thumb.Source=null;
        if (viewportAttachment != null)
        {
            using var stream = new MemoryStream(viewportAttachment);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.DecodePixelWidth=140;bitmap.EndInit();
            Thumb.Source = bitmap;Thumb.Visibility = Visibility.Visible;FileLabel.Text = "Rhino viewport · vision model";
            AttachmentBar.Visibility = Visibility.Visible;
            return;
        }
        if(attachment==null)return;
        FileLabel.Text=Path.GetFileName(attachment);
        AttachmentBar.Visibility=Visibility.Visible;
        if(ImageMime(attachment)==null){Thumb.Visibility=Visibility.Collapsed;return;}
        Thumb.Visibility=Visibility.Visible;
        try{
            var image=new BitmapImage();
            using var stream=File.OpenRead(attachment);image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.DecodePixelWidth=140;image.EndInit();image.Freeze();
            Thumb.Source=image;FileLabel.Text=Path.GetFileName(attachment);AttachmentBar.Visibility=Visibility.Visible;
        }catch{Thumb.Visibility=Visibility.Collapsed;}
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
    void RemoveReference() { attachment=null; viewportAttachment=null; DisplayAttachment(); }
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
