using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Studio;

public partial class StudioWindow
{
    readonly ChatArchive archive;
    Guid conversationId=Guid.NewGuid();

    string? saveError;
    bool SaveConversation(JsonArray? messages=null)
    {
        try { archive.Save(conversationId,Prompt.Text,messages??history); saveError=null;return true; }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { saveError=Status.Text="Conversation could not be saved · "+ex.Message;return false; }
    }

    void RestoreConversation(ArchivedChat thread)
    {
        conversationId=thread.Id;
        history=thread.Messages.DeepClone().AsArray();
        if(history.FirstOrDefault() is JsonObject system && (string?)system["role"]=="system")
            system["content"]=Workspace.SystemPrompt;
        else history.Insert(0,History()[0]!.DeepClone());
        Messages.Children.Clear();
        activity=null;currentStep=null;
        RemoveReference();
        Prompt.Text=thread.Draft;
        foreach(var entry in history.OfType<JsonObject>())
        {
            string text=ChatArchive.DisplayText(entry);
            if(string.IsNullOrWhiteSpace(text))continue;
            string? label=(string?)entry["role"] switch
            {
                "user"=>"You","assistant"=>"Archi-Tec","tool"=>"Tool receipt",_=>null
            };
            if(label is not null)Message(label,label=="Tool receipt"&&entry["name"] is {} name?name+"\n"+text:text);
        }
        if(Messages.Children.Count==0)ShowWelcome();
        Status.Text="Conversation restored · "+Target;
        Scroll.ScrollToEnd();
    }

    sealed record HistoryRow(ArchivedChat Thread, string Heading, string Detail, FlowDirection HeadingDirection);
    HistoryRow[] savedHistory=[];

    void OpenHistory(object sender,RoutedEventArgs e)
    {
        if(busy||voice.Recording)return;
        if(HistoryPane.Visibility==Visibility.Visible){CloseHistory();return;}
        ShowChat();
        if (!SaveConversation()) return;
        try
        {
            savedHistory=archive.List().Select(thread=>
            {
                var user=thread.Messages.FirstOrDefault(m=>(string?)m?["role"]=="user");
                string text=user is null?thread.Draft:ChatArchive.DisplayText(user);
                string heading=text.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                    .FirstOrDefault()??"Conversation";
                string detail=thread.Updated.ToLocalTime().ToString("g");
                if(user is null)detail="Draft · "+detail;
                return new HistoryRow(thread,heading,detail,ChatOutput.Direction(heading));
            }).ToArray();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { Status.Text="History could not be opened · "+ex.Message;return; }

        HistorySearch.Clear();
        RefreshHistory();
        if(savedHistory.FirstOrDefault(row=>row.Thread.Id==conversationId) is {} current)
        {
            HistoryList.SelectedItem=current;
            HistoryList.ScrollIntoView(current);
        }
        SetRail(false);
        WorkspaceRoot.Visibility=Visibility.Collapsed;
        HistoryPane.Visibility=Visibility.Visible;
        HistorySearch.Focus();
    }

    void FilterHistory(object sender,TextChangedEventArgs e)
    {
        if(HistoryList is not null)RefreshHistory();
    }

    void RefreshHistory()
    {
        string query=HistorySearch.Text.Trim();
        var rows=query.Length==0?savedHistory:savedHistory.Where(row=>
            row.Heading.Contains(query,StringComparison.CurrentCultureIgnoreCase)||
            row.Thread.Draft.Contains(query,StringComparison.CurrentCultureIgnoreCase)||
            row.Thread.Messages.OfType<JsonObject>().Any(message=>
                (string?)message["role"] is "user" or "assistant" &&
                ChatArchive.DisplayText(message).Contains(query,StringComparison.CurrentCultureIgnoreCase))).ToArray();
        HistoryList.ItemsSource=rows;
        HistoryList.SelectedIndex=rows.Length==0?-1:0;
        HistoryEmpty.Text=savedHistory.Length==0
            ?"Your saved conversations will appear here."
            :"No conversations match your search.";
        HistoryEmpty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
    }

    void HistorySelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(ResumeHistoryButton is not null)ResumeHistoryButton.IsEnabled=HistoryList.SelectedItem is HistoryRow;
    }

    void CloseHistoryClick(object sender,RoutedEventArgs e)=>CloseHistory();

    void CloseHistory()
    {
        HistoryPane.Visibility=Visibility.Collapsed;
        WorkspaceRoot.Visibility=Visibility.Visible;
        HistoryButton.Focus();
    }

    void ResumeHistoryClick(object sender,RoutedEventArgs e)=>ResumeHistory();

    void ResumeHistoryDoubleClick(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(HistoryList,source) is ListBoxItem)ResumeHistory();
    }

    void HistoryListKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;
        ResumeHistory();
        e.Handled=true;
    }

    void ResumeHistory()
    {
        if(HistoryList.SelectedItem is not HistoryRow row)return;
        if(row.Thread.Id!=conversationId)RestoreConversation(row.Thread);
        CloseHistory();
        Prompt.Focus();
    }
}
