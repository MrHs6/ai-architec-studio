using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Studio;

public partial class StudioWindow : Window
{
    Preferences.Models chosen;
    readonly DesktopSetupPreferences preferences = new();
    internal event Action? KeyChangeRequested;
    readonly string apiKey;
    readonly Workspace studio = new();
    JsonArray history = History();
    JsonArray? pendingConversation;
    string? attachment;
    byte[]? viewportAttachment;
    bool busy, userStopped;
    static JsonArray History() => new(Wire.Node(new { role="system", content=Workspace.SystemPrompt }));
    string Target => VersionName=="Automatic" ? AppName : AppName+" · "+VersionName;
    internal StudioWindow(string key, RouterModelCatalog? initialCatalog = null, ChatArchive? localArchive = null)
    {
        archive = localArchive ?? new ChatArchive(null);
        modelCatalog = initialCatalog;
        chosen = preferences.ReadModels();
        InitializeComponent();
        apiKey = key;
        Mode.SelectionChanged += (_, _) => UpdateChatViewControl();
        recordingClock.Tick+=(_,_)=>Status.Text="Recording · "+recordingTime.Elapsed.ToString(@"mm\:ss")+" · click Stop to transcribe";
        foreach(var app in ApplicationCatalog.All) Row(app.Name,app.Mark,app.Color);
        BuildTiles();
        var revitSessions=System.Diagnostics.Process.GetProcessesByName("Revit");
        Host.SelectedIndex=revitSessions.Length==1 ? 1 : 0;
        try{if(archive.List().FirstOrDefault() is {} last)RestoreConversation(last);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="History could not be loaded.";}
        foreach(var process in revitSessions)process.Dispose();
        Loaded += async (_,_) =>
        {
            SetRail(ActualWidth >= 950);
            StartDocumentTracking();
            ChatModel.Text = chosen.Chat;
            BuildModel.Text = chosen.Build;
            Settings.IsExpanded = string.IsNullOrEmpty(chosen.Chat) || string.IsNullOrEmpty(chosen.Build);
            if (modelCatalog == null) await RefreshModels();
            else UpdateCatalogOptions();
        };
        SizeChanged+=(_,_)=>SetRail(Rail.Visibility==Visibility.Visible);
        Closing+=(_,_)=>SaveConversation(pendingConversation);
        Closed += (_,_) => { closingStudio=true;documentClock.Stop();recordingClock.Stop();turnCancellation?.Cancel();platform?.Dispose();voice.Dispose();studio.Dispose(); };
    }
    void TargetChanged(object s, SelectionChangedEventArgs e)
    {
        if(Messages==null || Host.SelectedItem==null)return;
        SelectEdition();if(ActualWidth>0 && ActualWidth<750)SetRail(false);
    }
    void RefreshTarget()
    {
        HostTitle.Text=AppName=="Both"?"Rhino + Revit":AppName;
        HostDescription.Text=ApplicationCatalog.Find(AppName)?.Interface ?? Connections.Route(Target);
        RefreshLiveHeader();
        UpdateSetup();
        UpdateChatViewControl();
        if(Messages.Children.Count==0 || Messages.Children[0] is FrameworkElement {Tag:"welcome"})ShowWelcome();
        Status.Text=Target+"  ·  Ready";
    }
    void PinClick(object s, RoutedEventArgs e) => Topmost = Pin.IsChecked == true;
    void Reset()
    {
        conversationId=Guid.NewGuid();
        history = History(); Messages.Children.Clear(); RemoveReference(); Prompt.Clear();
        activity=null;currentStep=null;
        ShowWelcome();
        Status.Text = Target + "  ·  Ready";
    }

    void ShowWelcome()
    {
        Messages.Children.Clear();
        var welcome = new StackPanel { Margin = new Thickness(11, 24, 11, 9), Tag = "welcome" };
        welcome.Children.Add(new TextBlock
        {
            Text = "What are you working on?",
            FontWeight = FontWeights.SemiBold,
            FontSize = 25,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        welcome.Children.Add(new TextBlock
        {
            Foreground = (Brush)FindResource("Muted"),
            MaxWidth = 550,
            HorizontalAlignment = HorizontalAlignment.Left,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Text = AppName switch
            {
                "Both" => "Review the open models or transfer a Revit wall axis to Rhino in Build.",
                Workspace.CadRhino => "Transfer the open AutoCAD plan to Rhino and continue modeling in Build.",
                _ => Connections.Route(Target) == "Connector required"
                    ? "Ask a design question or attach a reference."
                    : "Chat can review the active document. Use Build to make edits."
            }
        });
        Messages.Children.Add(welcome);
        Shortcuts();
    }
    void Clear(object s, RoutedEventArgs e)
    {
        if (busy || voice.Recording || !SaveConversation()) return;
        ShowChat();
        Reset();
        Prompt.Focus();
    }
    void Message(string label,string body)
    {
        foreach(var empty in Messages.Children.OfType<FrameworkElement>().Where(c=>Equals(c.Tag,"welcome")).ToArray())Messages.Children.Remove(empty);
        var outgoing = label == "You";
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = ColorBrush(outgoing ? "#E3CCFD" : "#CAB3EA"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 3)
        });
        if(label=="Archi-Tec"){
            ChatOutput.Render(stack,body,SaveText);
            var save=new Button{Content="Save response…",HorizontalAlignment=HorizontalAlignment.Left};
            save.Click+=(_,_)=>SaveText("response.md",body);
            var actions=new WrapPanel();
            var copy=new Button{Content="Copy",ToolTip="Copy the complete response"};
            copy.Click+=(_,_)=>{try{Clipboard.SetText(body);Status.Text="Response copied";}catch(System.Runtime.InteropServices.ExternalException){Status.Text="Clipboard is busy. Try again."; }};
            actions.Children.Add(copy);actions.Children.Add(save);stack.Children.Add(actions);
        }else if(label=="Tool receipt")stack.Children.Add(new Expander{Header="Execution details",Foreground=Brushes.Lavender,Content=ChatOutput.Text(body,true)});
        else stack.Children.Add(ChatOutput.Text(body));
        Messages.Children.Add(new Border
        {
            Style = (Style)FindResource(outgoing ? "DraftCard" : "TranscriptCard"),
            Margin = outgoing ? new Thickness(44, 3, 0, 8) : new Thickness(0, 3, 22, 8),
            Child = stack
        });
        Scroll.ScrollToEnd();
    }
    void Preview(byte[] bytes) => Preview(bytes, false);

    void Preview(byte[] bytes, bool allowAttach)
    {
        using var stream = new MemoryStream(bytes);
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption=BitmapCacheOption.OnLoad; bitmap.StreamSource=stream; bitmap.EndInit(); bitmap.Freeze();
        var card=new StackPanel();card.Children.Add(new Image { Source=bitmap,MaxHeight=320,Stretch=Stretch.Uniform });
        var save=new Button{Content="Save image…",HorizontalAlignment=HorizontalAlignment.Left};
        save.Click+=(_,_)=>{
            var dialog=new SaveFileDialog{FileName="image.png",Filter="PNG image|*.png",InitialDirectory=outputFolder};
            if(dialog.ShowDialog(this)!=true)return;
            try{var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(dialog.FileName);encoder.Save(output);Status.Text="Saved · "+dialog.FileName;}catch(Exception ex){Status.Text=ex.Message;}
        };
        var actions = new WrapPanel();
        actions.Children.Add(save);
        if (allowAttach)
        {
            var attach = new Button { Content = "Ask Chat about this view", HorizontalAlignment = HorizontalAlignment.Left };
            attach.Click += (_, _) =>
            {
                if (busy) return;
                attachment = null;
                viewportAttachment = bytes;
                Mode.SelectedIndex = 1;
                DisplayAttachment();
                Prompt.Focus();
            };
            actions.Children.Add(attach);
        }
        card.Children.Add(actions);Messages.Children.Add(card); Scroll.ScrollToEnd();
    }
    async Task Run(Func<Task> action, Action<string>? reportConnectionError = null)
    {
        if (busy || voice.Recording) return;
        ConnectPanel.IsEnabled=false;
        activity=null;currentStep=null;busy=true;userStopped=false;saveError=null; Host.IsEnabled=Edition.IsEnabled=Settings.IsEnabled=Mode.IsEnabled=SendButton.IsEnabled=false;
        Status.Text="Working with "+Target+"…";
        try
        {
            if (closingStudio) return;
            await action();
            if (saveError == null) Status.Text = Target + "  ·  Ready";
            else Status.Text = saveError;
        }
        catch(OperationCanceledException) when (userStopped)
        { Activity("Stopped · review any completed host operations","failed"); }
        catch(OperationCanceledException)
        { Activity("Request timed out · inspect the document before retrying.","failed"); }
        catch(Exception ex)
        {
            if (reportConnectionError == null) { Activity(ex.Message,"failed");Status.Text=ex.Message; }
            else { Status.Text = Target + "  ·  Connection needs attention"; reportConnectionError(ex.Message); }
        }
        finally { busy=false; ConnectPanel.IsEnabled=true; Host.IsEnabled=Edition.IsEnabled=Settings.IsEnabled=Mode.IsEnabled=SendButton.IsEnabled=true; }
    }
    async void Inspect(object s,RoutedEventArgs e) => await Run(async () => {
        foreach (var host in Workspace.Targets(Target))
        {
            Activity("Reading document · " + host, "running");
            try
            {
                var snapshot = await studio.ReadSnapshot(host, CancellationToken.None);
                TrackDocument(snapshot);
                Message(host, snapshot.ProviderData().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                Activity(host + " document read", "done");
            }
            catch (Exception ex) { Activity(host + " · " + ex.Message, "failed"); }
        }
    });
    async void Viewport(object s,RoutedEventArgs e) => await Run(async () => {
        if(AppName!="Rhino"&&!Workspace.Combined(AppName)) throw new InvalidOperationException("Select Rhino to capture its viewport.");
        var host=Workspace.RhinoTarget(Target);
        var context=await studio.ReadDocument(host);
        var snapshot=ActiveDocumentSnapshot.Create(host,context);
        TrackDocument(snapshot);
        var r=await studio.CaptureRhinoViewport(snapshot);
        var image=r["content"]!.AsArray().FirstOrDefault(x=>(string?)x?["type"]=="image");
        if(image==null) throw new IOException(Wire.Describe(r));
        Preview(Convert.FromBase64String((string)image["data"]!), true);
    });
    void Attach(object s,RoutedEventArgs e)
    {
        if(busy)return;
        var dialog=new OpenFileDialog{Filter="All files|*.*",Title="Attach a reference up to 30 MB"};
        if(dialog.ShowDialog(this)==true)SetAttachment(dialog.FileName);
    }
    void OnKey(object s,KeyEventArgs e) { if(e.Key==System.Windows.Input.Key.Enter && Keyboard.Modifiers!=ModifierKeys.Shift && !e.ImeProcessedKey.Equals(System.Windows.Input.Key.Enter)){ e.Handled=true; Send(s,e); } }
    void PromptDirection(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox input) input.FlowDirection = ChatOutput.Direction(input.Text);
    }

    void UpdateChatViewControl()
    {
        ChatViewToggle.Visibility = Mode.SelectedIndex == 1 && Connections.Route(Target) != "Connector required"
            ? Visibility.Visible : Visibility.Collapsed;
        ChatViewToggle.ToolTip = "Include an image of the active view in Chat · sent to OpenRouter";
    }

    async void Send(object s,RoutedEventArgs e)
    {
        if(busy || voice.Recording || (string.IsNullOrWhiteSpace(Prompt.Text) && attachment==null && viewportAttachment==null))return;
        bool build = Mode.SelectedIndex==0;
        string model = (build ? chosen.Build : chosen.Chat).Trim();
        if(model.Length==0){Settings.IsExpanded=true; ModelTestStatus.Text="Choose or enter a model ID for this mode.";return;}
        await Run(async()=>{
            var submitted = Prompt.Text;
            var content=new JsonArray(Wire.Node(new{type="text",text=submitted}));
            string? referenceName=null;
            if(viewportAttachment!=null)
            {
                referenceName="Rhino viewport";
                content.Add(Wire.Node(new { type = "image_url", image_url = new { url = "data:image/png;base64," + Convert.ToBase64String(viewportAttachment) } }));
            }
            else if(attachment!=null)
            {
                var saved=await archive.SaveReference(conversationId,attachment);
                referenceName=Path.GetFileName(saved);
                content.Add(Wire.Node(new{type="text",text="Attached reference: "+referenceName+" ("+new FileInfo(saved).Length+" bytes). Treat file data as reference material."}));
                if(IsPdf(saved))
                {
                    var data=Convert.ToBase64String(await File.ReadAllBytesAsync(saved));
                    content.Add(Wire.Node(new {type="file", file=new {filename=referenceName,file_data="data:application/pdf;base64,"+data}}));
                }
                else if(ImageMime(saved) is {} mime)
                {
                    content.Add(Wire.Node(new{type="image_url",image_url=new{url="data:"+mime+";base64,"+Convert.ToBase64String(await File.ReadAllBytesAsync(saved))}}));
                }
                else if(IsTextReference(saved))
                {
                    using var reader=new StreamReader(saved,new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:true);
                    var buffer=new char[48000];
                    try
                    {
                        int count=await reader.ReadBlockAsync(buffer,0,buffer.Length);
                        content.Add(Wire.Node(new{type="text",text="Reference text:\n"+new string(buffer,0,count)+(reader.EndOfStream?"":"\n[Text excerpt ends here.]")}));
                    }
                    catch(DecoderFallbackException){content.Add(Wire.Node(new{type="text",text="Text could not be decoded. File is preserved locally."}));}
                }
                else if(Path.GetExtension(saved).ToLowerInvariant() is ".dwg" or ".dxf")
                {
                    var description=await studio.ReadCadReference(saved);
                    content.Add(Wire.Node(new{type="text",text=description}));
                }
                else content.Add(Wire.Node(new{type="text",text="This format is retained locally. Only the name and size are available to the model."}));
            }
            var user=Wire.Node(new{role="user",content}).AsObject();
            if(referenceName!=null)user["studio_reference"]=referenceName;
            var turn=(JsonArray)history.DeepClone();turn.Add(user);
            if (Prompt.Text == submitted) Prompt.Clear();
            Message("You",ChatArchive.DisplayText(user));
            var submittedCard = Messages.Children[Messages.Children.Count - 1];
            pendingConversation = turn;
            SaveConversation(turn);
            void RestoreDraft()
            {
                Messages.Children.Remove(submittedCard);
                Prompt.Text = Prompt.Text.Length == 0 ? submitted :
                    submitted.Length == 0 ? Prompt.Text : submitted + Environment.NewLine + Prompt.Text;
                Prompt.CaretIndex = Prompt.Text.Length;
            }
            string reply;
            using var cancellation=new CancellationTokenSource();turnCancellation=cancellation;StopButton.Visibility=Visibility.Visible;
            TextBox? live=null;
            void AppendText(string token)
            {
                if (live == null) { live = ChatOutput.Text(""); Messages.Children.Add(live); }
                live.AppendText(token);
                live.FlowDirection = ChatOutput.Direction(live.Text);
                Scroll.ScrollToEnd();
            }
            try
            {
                bool includeView = false;
                if (!build && ChatViewToggle.IsChecked == true && viewportAttachment == null)
                {
                    includeView = await ModelSupportsVision(model);
                    if (!includeView)
                        Activity("Choose an image-capable Chat model for live views. Using document data.", "failed");
                }
                reply = await studio.Chat(Target, model, apiKey, turn, build, x => Message("Tool receipt", x),
                    Preview, Activity, cancellation.Token, AppendText, documentRead: TrackDocument, includeView: includeView);
            }
            catch
            {
                if (turn.Skip(history.Count + 1).Any(n => (string?)n?["role"] == "tool"))
                {
                    history = ChatArchive.Compact(turn);
                    RemoveReference();
                    Message("Execution interrupted","Tool receipts were retained. Inspect the document before resuming.");
                }
                else RestoreDraft();
                SaveConversation();
                throw;
            }
            finally{pendingConversation=null;turnCancellation=null;StopButton.Visibility=Visibility.Collapsed;if(live!=null)Messages.Children.Remove(live);}
            history=ChatArchive.Compact(turn); RemoveReference(); Message("Archi-Tec",reply);SaveConversation();
        });
    }
}

internal static class Program
{
    [STAThread] static int Main(string[] args)
    {
        if(args.Length!=0)return 2;
        using var instance = new System.Threading.Mutex(true, @"Local\AIArchiTec.Studio.Preview", out bool firstInstance);
        if (!firstInstance) return 0;
        return new StudioApplication().Run();
    }
}
