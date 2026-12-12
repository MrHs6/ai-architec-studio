using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Documents;
using Microsoft.Win32;

namespace Studio;

internal static class ChatOutput
{
    internal static FlowDirection Direction(string text) =>
        Regex.IsMatch(text, @"^[^a-zA-Z\p{IsArabic}]*[\p{IsArabic}]") ?
            FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    internal static TextBox Text(string value,bool code=false)=>new(){
        Text=value,IsReadOnly=true,TextWrapping=code?TextWrapping.NoWrap:TextWrapping.Wrap,
        HorizontalScrollBarVisibility=code?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled,
        FontFamily=new FontFamily(code?"Consolas":"Segoe UI Variable, Segoe UI, Tahoma"),FontSize=14,
        Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0,4,0,4),
        FlowDirection=code ? FlowDirection.LeftToRight : Direction(value)};
    static void AddInlines(InlineCollection target,string text)
    {
        foreach(var span in Regex.Split(text,@"(\*\*[^*]+\*\*|`[^`]+`|\*[^*]+\*)"))
        {
            if(span.StartsWith("**") && span.EndsWith("**") && span.Length>4)target.Add(new Bold(new Run(span[2..^2])));
            else if(span.StartsWith("`") && span.EndsWith("`") && span.Length>2)
                target.Add(new Run(span[1..^1]){FontFamily=new FontFamily("Consolas"),Foreground=Brushes.Plum,FlowDirection=FlowDirection.LeftToRight});
            else if(span.StartsWith('*')&&span.EndsWith('*')&&span.Length>2)target.Add(new Italic(new Run(span[1..^1])));
            else target.Add(new Run(span));
        }
    }

    static RichTextBox Paragraphs(string text)
    {
        var document=new FlowDocument {PagePadding=new Thickness(0),FontSize=14,LineHeight=22,FontFamily=new FontFamily("Segoe UI Variable, Segoe UI, Tahoma")};
        System.Windows.Documents.List? list=null;
        bool numbered=false;
        foreach(string line in text.Split('\n'))
        {
            var marker=Regex.Match(line,@"^\s*(?<marker>[-+*]|\d{1,5}[.)])\s+(?<body>.+)$");
            string value=marker.Success?marker.Groups["body"].Value:line;
            var flow=Direction(value);
            var paragraph=new Paragraph {Margin=new Thickness(0,0,0,string.IsNullOrWhiteSpace(value)?5:2),FlowDirection=flow};
            AddInlines(paragraph.Inlines,value);
            if(!marker.Success){document.Blocks.Add(paragraph);list=null;continue;}
            bool isNumber=char.IsDigit(marker.Groups["marker"].Value[0]);
            if(list is null || isNumber!=numbered || list.FlowDirection!=flow)
            {
                numbered=isNumber;
                list=new System.Windows.Documents.List
                {
                    MarkerStyle=numbered?TextMarkerStyle.Decimal:TextMarkerStyle.Disc,MarkerOffset=4,
                    Padding=flow==FlowDirection.RightToLeft?new Thickness(0,0,22,0):new Thickness(22,0,0,0),
                    FlowDirection=flow,Margin=new Thickness(0,3,0,5)
                };
                if(numbered)list.StartIndex=Math.Max(1,int.Parse(marker.Groups["marker"].Value[..^1]));
                document.Blocks.Add(list);
            }
            list.ListItems.Add(new ListItem(paragraph));
        }
        return new RichTextBox(document){IsReadOnly=true,Foreground=Brushes.WhiteSmoke,Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0)};
    }
    internal static string Csv(IEnumerable<string[]> rows)=>string.Join("\r\n",rows.Select(row=>string.Join(",",row.Select(c=>"\""+c.Replace("\"","\"\"")+"\""))));
    internal static string[] Cells(string line)=>Regex.Split(line.Trim().Trim('|'),@"(?<!\\)\|").Select(c=>c.Trim().Replace("\\|","|")).ToArray();
    internal static void Render(StackPanel view,string message,Action<string,string> save)
    {
        var lines=message.Replace("\r\n","\n").Split('\n');
        var paragraph=new List<string>();
        void Flush(){if(paragraph.Count>0){view.Children.Add(Paragraphs(string.Join("\n",paragraph)));paragraph.Clear();}}
        void Download(string title,string filename,string content){
            var b=new Button{Content=title,HorizontalAlignment=HorizontalAlignment.Left};
            b.Click+=(_,_)=>save(filename,content);view.Children.Add(b);
        }
        for(int i=0;i<lines.Length;i++){
            var line=lines[i];
            if(line.TrimStart().StartsWith("```")){
                Flush();var language=line.Trim()[3..].Trim();var block=new List<string>();
                while(++i<lines.Length&&!lines[i].TrimStart().StartsWith("```"))block.Add(lines[i]);
                string content=string.Join("\n",block);
                view.Children.Add(Text(content,true));
                var ext=language switch{"json" or "csv" or "md" or "svg" or "xml" or "html" or "css" or "py" or "cs" or "js" or "yaml"=>language,_=>"txt"};
                Download("Save "+ext.ToUpperInvariant()+"…","output."+ext,content);
            }else if(line.Contains('|') && i+1<lines.Length && lines[i+1].Contains('|') && Cells(lines[i+1]).All(c=>Regex.IsMatch(c,@"^:?-{3,}:?$"))){
                Flush();var rows=new List<string[]>{Cells(line)};i++;
                while(i+1<lines.Length && lines[i+1].Contains('|') && Cells(lines[i+1]).Length==rows[0].Length)rows.Add(Cells(lines[++i]));
                var grid=new Grid{FlowDirection=Direction(string.Join(" ",rows[0]))};int n=rows[0].Length;
                for(int c=0;c<n;c++)grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto,MaxWidth=310});
                for(int r=0;r<rows.Count;r++){
                    grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                    for(int c=0;c<rows[r].Length;c++){
                        var body=new TextBlock{TextWrapping=TextWrapping.Wrap,FlowDirection=Direction(rows[r][c]),FontWeight=r==0?FontWeights.SemiBold:FontWeights.Normal};
                        AddInlines(body.Inlines,rows[r][c]);
                        var cell=new Border{Padding=new Thickness(10,7,10,7),
                            Background=r==0?new SolidColorBrush(Color.FromRgb(64,51,80)):r%2==0?new SolidColorBrush(Color.FromRgb(38,31,48)):Brushes.Transparent,
                            BorderBrush=new SolidColorBrush(Color.FromRgb(71,61,83)),BorderThickness=new Thickness(0,0,.5,.5),Child=body};
                        Grid.SetRow(cell,r);Grid.SetColumn(cell,c);grid.Children.Add(cell);
                    }
                }
                view.Children.Add(new ScrollViewer{Content=grid,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,Margin=new Thickness(0,5,0,4)});
                Download("Export table · CSV…","table.csv",Csv(rows));
            }else if(Regex.IsMatch(line,@"^#{1,6} ")){
                Flush();var heading=Text(line.TrimStart('#',' '));heading.FontWeight=FontWeights.SemiBold;heading.FontSize=17;view.Children.Add(heading);
            }else paragraph.Add(line);
        }
        Flush();
    }
}
