using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Studio;
internal static class WorkspaceLayout
{
    public static void Verify(string output)
    {
        Exception? error=null;
        var thread=new Thread(()=>{
            try{
                var application=new Application();
                var window=new StudioWindow("fixture", localArchive: new ChatArchive(null, Path.GetDirectoryName(Path.GetFullPath(output))));
                var hosts=(ListBox)window.FindName("Host");
                if(hosts.Items.Count<12)throw new Exception("Missing host rows.");
                var edit=(TextBox)window.FindName("Prompt");
                hosts.SelectedIndex=0;edit.Text="Review the envelope.";
                hosts.SelectedIndex=1;hosts.SelectedIndex=0;
                if(edit.Text!="Review the envelope.")throw new Exception("Lost draft");
                var edition=(ComboBox)window.FindName("Edition");edition.SelectedIndex=2;
                if(edit.Text!="Review the envelope.")throw new Exception("Changing edition lost the shared draft");
                edition.SelectedIndex=0;
                window.SetRail(true);
                if(((FrameworkElement)window.FindName("Rail")).Visibility!=Visibility.Visible)throw new Exception("Rail failed to open.");
                window.SetRail(false);
                var blocks=new StackPanel();ChatOutput.Render(blocks,"# Design review\n| A | B |\n| --- | --- |\n| 1 | 2 |\n```json\n{}\n```",(_,_)=>{});
                if(blocks.Children.OfType<Button>().Count()!=2 || !blocks.Children.OfType<ScrollViewer>().Any())throw new Exception("Missing table or file export.");
                if(ChatOutput.Csv(new[]{new[]{"a,b","c\"d"}})!="\"a,b\",\"c\"\"d\"")throw new Exception("CSV quoting");
                var content=(FrameworkElement)window.Content;
                var settings=(Expander)window.FindName("Settings");
                settings.IsExpanded=true;
                content.Measure(new Size(410,570));content.Arrange(new Rect(0,0,410,570));content.UpdateLayout();
                foreach(string name in new[]{"ChatModel","BuildModel"}){
                    var combo=(ComboBox)window.FindName(name);
                    combo.ApplyTemplate();
                    if(combo.Template.FindName("PART_EditableTextBox",combo) is not TextBox editor || editor.Visibility!=Visibility.Visible)throw new Exception("Missing manual model input");
                    editor.Text="vendor/"+name; if(combo.Text!=editor.Text)throw new Exception("Manual model ID was lost");
                }
                if(!settings.IsVisible && settings.Visibility!=Visibility.Visible)throw new Exception("Settings not accessible");
                if(edit.ActualWidth<150 || edit.ActualHeight<32)throw new Exception("Compact composer unusable");
                settings.IsExpanded=false;
                var inputs = Enumerable.Range(1,8).Select(i => {
                    var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, Guid.NewGuid()+".py");
                    File.WriteAllText(path,"# test");
                    return new ChatReference(path);
                }).ToList();
                try
                {
                    if (!window.TryAddReferences(inputs)) throw new Exception("Cannot attach eight references.");
                    content.Measure(new Size(410,570));content.Arrange(new Rect(0,0,410,570));content.UpdateLayout();
                    var rows = (StackPanel)window.FindName("ReferenceRows");
                    if (rows.Children.Count != 8 || edit.ActualHeight < 32) throw new Exception("Compact reference layout failed.");
                    var preview=new RenderTargetBitmap(410,570,96,96,PixelFormats.Pbgra32);
                    preview.Render(content);
                    var frame=new PngBitmapEncoder();frame.Frames.Add(BitmapFrame.Create(preview));
                    using (var file=File.Create(output+".references.png")) frame.Save(file);
                    var remove = ((DockPanel)rows.Children[0]).Children.OfType<Button>().Single();
                    remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (rows.Children.Count != 7) throw new Exception("Could not remove reference.");
                    var bar = (StackPanel)window.FindName("AttachmentBar");
                    ((DockPanel)bar.Children[0]).Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (bar.Visibility != Visibility.Collapsed) throw new Exception("Clear all failed.");
                }
                finally { foreach (var input in inputs) File.Delete(input.FilePath!); }
                window.SetRail(true);
                content.Measure(new Size(990,720));content.Arrange(new Rect(0,0,990,720));content.UpdateLayout();
                var bmp=new RenderTargetBitmap(990,720,96,96,PixelFormats.Pbgra32);bmp.Render(content);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                using var stream=File.Create(output);png.Save(stream);
                window.Close();
                Console.WriteLine("PASS desktop layout, host catalog, edition changes and shared drafts.");
            }catch(Exception ex){error=ex;}
        });thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();if(error!=null)throw error;
    }
}

