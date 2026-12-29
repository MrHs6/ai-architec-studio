using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
namespace Studio;

public partial class StudioWindow
{
    CancellationTokenSource? turnCancellation;
    void StopTurn(object sender,RoutedEventArgs e){userStopped=true;turnCancellation?.Cancel();Status.Text="Stopping after any active host operation…";}
    string? outputFolder;
    StackPanel? activity;
    TextBlock? currentStep;
    internal void SetRail(bool open)
    {
        bool overlay=ActualWidth>0 && ActualWidth<750;
        RailWidth.Width=new GridLength(open && !overlay?190:0);
        Rail.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        Rail.Width=190;Rail.HorizontalAlignment=HorizontalAlignment.Left;
        Grid.SetColumnSpan(Rail,overlay?2:1);Panel.SetZIndex(Rail,2);
    }
    void ToggleRail(object s,RoutedEventArgs e){ ShowChat(); SetRail(Rail.Visibility!=Visibility.Visible); }
    void ProviderMenu(object s,RoutedEventArgs e){ShowChat();Settings.IsExpanded=!Settings.IsExpanded;}
    void Menu(Button anchor,params (string title,Action command)[] items)
    {
        var popup=new ContextMenu{Style=(Style)FindResource("PopupMenu"),PlacementTarget=anchor,Placement=PlacementMode.Bottom,Background=Appearance.Paint("Sheet"),Foreground=Appearance.Paint("Ink")};
        foreach(var (title,command) in items)
        {
            var icon=title switch {
                "Rhino + Revit" or Workspace.CadRhino=>"flow",
                "Model and API settings"=>"settings", "Studio settings"=>"account",
                "Connection guide" or "Developer documentation"=>"book",
                "Export conversation…"=>"export", "Choose output folder…"=>"folder",
                "Capture viewport"=>"camera", "Inspect document"=>"search", _=>"apps"
            };
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            row.Children.Add(new StudioGlyph{Kind=icon});
            row.Children.Add(new TextBlock{Text=title,Margin=new Thickness(10,0,4,0)});
            var item=new MenuItem{Style=(Style)FindResource("PopupOption"),Header=row};
            System.Windows.Automation.AutomationProperties.SetName(item,title);
            item.Click+=(_,_)=>command();
            popup.Items.Add(item);
        }
        popup.IsOpen=true;
    }
    void WorkspaceMenu(object s,RoutedEventArgs e)
    {
        ShowChat();
        Menu((Button)s,
            ("Model and API settings",()=>ProviderMenu(s,e)),
            ("Studio settings",()=>StudioMenu(s,e)),
            ("Export conversation…",()=>ExportThread(s,e)),
            ("Choose output folder…",ChooseFolder),
            ("Connection guide",()=>OpenConnectionGuide(s,e)),
            ("Developer documentation",()=>DocsClick(s,e)));
    }
    void StudioMenu(object s,RoutedEventArgs e)=>OpenStudioPage("Studio settings");
    void OpenLink(string url){try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}catch(Exception ex){Status.Text=ex.Message;}}
    void ChooseFolder(){var dialog=new OpenFolderDialog{Title="Choose the default folder for this session"};if(dialog.ShowDialog(this)==true){outputFolder=dialog.FolderName;Status.Text="Output folder · "+outputFolder;}}
    void SaveText(string filename,string content)
    {
        var dialog=new SaveFileDialog{FileName=filename,DefaultExt=Path.GetExtension(filename),InitialDirectory=outputFolder??Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),OverwritePrompt=true};
        if(dialog.ShowDialog(this)!=true)return;
        try{File.WriteAllText(dialog.FileName,content,new UTF8Encoding(Path.GetExtension(dialog.FileName).Equals(".csv",StringComparison.OrdinalIgnoreCase)));outputFolder=Path.GetDirectoryName(dialog.FileName);Status.Text="Saved · "+dialog.FileName;}catch(Exception ex){Status.Text=ex.Message;}
    }
    void ExportThread(object s,RoutedEventArgs e)
    {
        var doc=new StringBuilder("# "+Target+" conversation\n");
        foreach(var m in history){
            var role=(string?)m?["role"];
            if(role=="system")continue;
            var content=m is null?"":ChatArchive.DisplayText(m);
            if(!string.IsNullOrEmpty(content))doc.AppendLine("\n## "+role+"\n").AppendLine(content);
        }
        SaveText("conversation.md",doc.ToString());
    }
    void Activity(string text,string state)
    {
        if(activity==null){
            activity=new StackPanel{Margin=new Thickness(10,5,10,5)};
            Messages.Children.Add(new Expander{Header="Activity",IsExpanded=true,Foreground=Appearance.Paint("Link"),Content=activity,Margin=new Thickness(4,4,4,6)});
        }
        if(state=="running" || currentStep==null){currentStep=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,2)};activity.Children.Add(currentStep);}
        currentStep.Text=(state=="done"?"✓  ":state=="failed"?"!  ":"◌  ")+text;
        currentStep.Foreground=Appearance.Paint(state=="failed"?"Failure":state=="done"?"Success":"Link");
        Status.Text=text;
        if(state=="done" || state=="failed")currentStep=null;
        Scroll.ScrollToEnd();
    }
    async void RefreshModelsClick(object sender,RoutedEventArgs e)=>await RefreshModels();
    void ConfirmModels(object sender,RoutedEventArgs e)
    {
        var next=ModelPicker.Selection(ChatModel,BuildModel);
        var problem=modelCatalog==null ? "Refresh the OpenRouter catalog before confirming models." : modelCatalog.Validate(next);
        if(problem!=null){ModelTestStatus.Text=problem;return;}
        try{preferences.SaveModels(next);chosen=next;Settings.IsExpanded=false;Status.Text="Models saved · "+chosen.Chat+" / "+chosen.Build;}
        catch(Exception ex){ModelTestStatus.Text=ex.Message;}
    }

    RouterModelCatalog? modelCatalog;

    void BrowseModelCatalog(object sender,RoutedEventArgs e)
    {
        bool browseAll=BrowseAllCatalogModels.IsChecked==true;
        SettingsCatalogSearchRow.Visibility=browseAll ? Visibility.Visible : Visibility.Collapsed;
        UpdateCatalogOptions();
        if(browseAll)SettingsCatalogSearch.Focus();
    }

    void FilterModelCatalog(object sender,TextChangedEventArgs e)=>UpdateCatalogOptions();

    void UpdateCatalogOptions()
    {
        if(modelCatalog==null)return;
        bool browseAll=BrowseAllCatalogModels.IsChecked==true;
        var chat=modelCatalog.Options(build:false,browseAll,SettingsCatalogSearch.Text);
        var build=modelCatalog.Options(build:true,browseAll,SettingsCatalogSearch.Text);
        ModelPicker.Update(ChatModel,chat);
        ModelPicker.Update(BuildModel,build);
        ModelCatalogHelp.Text=browseAll
            ? $"{chat.Length} Chat models · {build.Length} Build models"
            : "Recommended models for your key. Build requires tool calling.";
    }

    Task? modelLoadTask;

    Task RefreshModels()
    {
        if (modelLoadTask == null || modelLoadTask.IsCompleted)
            modelLoadTask = LoadModelCatalog();
        return modelLoadTask;
    }

    async Task<bool> ModelSupportsVision(string id)
    {
        if (modelCatalog == null) await RefreshModels();
        return modelCatalog?.SupportsVision(id) == true;
    }

    async Task LoadModelCatalog()
    {
        ModelTestStatus.Text="Loading the OpenRouter catalog…";
        try {
            modelCatalog=new RouterModelCatalog(await RouterAccess.Models(apiKey));
            UpdateCatalogOptions();
            ModelTestStatus.Text="";
        }catch(Exception ex){ModelTestStatus.Text=ex.Message;}
    }
}
