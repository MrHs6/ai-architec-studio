using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Studio;
internal static class Onboarding
{
    internal static Task Check(string directory)
    {
        Exception? error=null;
        var thread=new Thread(()=>{
            try{
                var app=new Application();
                var isolated = Appearance.Current = new Appearance(directory);
                var choices = new StackPanel();
                isolated.AddPicker(choices);
                var choice = choices.Children.OfType<ComboBox>().Single();
                foreach (var m in new[]{Appearance.Mode.Light,Appearance.Mode.Dark,Appearance.Mode.System})
                {
                    choice.SelectedIndex=(int)m;
                    if (new Appearance(directory).Choice!=m) throw new Exception("Appearance not saved");
                }
                Appearance.Current.Apply(Appearance.Mode.Dark);
                var welcome = new WelcomeWindow();
                if (((FrameworkElement)welcome.FindName("TermsStep")).Visibility != Visibility.Visible ||
                    ((FrameworkElement)welcome.FindName("KeyStep")).Visibility != Visibility.Collapsed ||
                    ((FrameworkElement)welcome.FindName("ModelsStep")).Visibility != Visibility.Collapsed)
                    throw new Exception("OpenRouter setup must stay hidden until the terms are accepted.");
                var picker = (ComboBox)welcome.FindName("ChatChoice");
                var model = new RouterModel("openai/sample", "Sample model name", 1, true);
                ModelPicker.Update(picker, [model], "custom/existing");
                if (!picker.IsEditable || picker.Text != "custom/existing")
                    throw new Exception("The model picker lost a saved ID outside the recommended list.");
                picker.SelectedIndex = 0;
                if (picker.Text != model.Id)
                    throw new Exception("Choosing a friendly model label must enter its exact ID.");
                ModelPicker.Update(picker, []);
                if (picker.Text != model.Id)
                    throw new Exception("Filtering the model list must preserve the current selection.");
                Render((FrameworkElement)welcome.Content, 470, 380, Path.Combine(directory, "Studio-Terms.png"));
                var workspace=new StudioWindow("fixture", new RouterModelCatalog([model]), new ChatArchive(null, directory));
                Render((FrameworkElement)workspace.Content,510,680,Path.Combine(directory,"Studio-Connections.png"));
                var targets=(WrapPanel)workspace.FindName("HostTiles");
                Console.WriteLine("Detected apps: "+string.Join(", ",targets.Children.Cast<Button>().Select(t=>t.Tag)));
                var settings=(Expander)workspace.FindName("Settings");
                settings.IsExpanded=true;
                Render((FrameworkElement)workspace.Content,510,680,Path.Combine(directory,"Studio-API.png"));
                if(((FrameworkElement)workspace.FindName("WorkspaceRoot")).IsEnabled || !((ComboBox)workspace.FindName("ChatModel")).IsEditable)
                    throw new Exception("Modal settings focus or provider key inaccessible.");
                settings.IsExpanded=false;
                var mode=(ListBox)workspace.FindName("Mode");
                if(mode.SelectedIndex!=1 || mode.Items.Count!=2)throw new Exception("Chat / Build selector failed.");
                workspace.Show();
                Exception? dialogError=null;
                workspace.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(()=>{
                    try{
                        var account=workspace.OwnedWindows.Cast<Window>().Single();
                        try {
                            if(account.Title!="Studio settings")throw new Exception("Account panel failed.");
                            if (account.Content is not ScrollViewer { Content: StackPanel panel } ||
                                !panel.Children.OfType<Button>().Any(b => b.Name == "CheckStudioUpdate" && b.IsEnabled))
                                throw new Exception("Missing update check in Studio settings.");
                            Render((FrameworkElement)account.Content,382,515,Path.Combine(directory,"Studio-Account.png"));
                            var pickerMode = panel.Children.OfType<ComboBox>().Single(b=>b.Name=="AppearanceMode");
                            if(pickerMode.Items.Count!=3)throw new Exception("Missing appearance choices");
                            foreach(var theme in new[]{Appearance.Mode.Light,Appearance.Mode.Dark})
                            {
                                pickerMode.SelectedIndex=(int)theme;
                                if(((SolidColorBrush)workspace.Foreground).Color!=Appearance.Current["Ink"] ||
                                   ((SolidColorBrush)account.Foreground).Color!=Appearance.Current["Ink"] ||
                                   ((SolidColorBrush)welcome.Foreground).Color!=Appearance.Current["Ink"] ||
                                   ((RadialGradientBrush)account.Background).GradientStops[0].Color!=Appearance.Current["Glow"])
                                    throw new Exception("Appearance not refreshed: "+theme);
                                Render((FrameworkElement)workspace.Content,1000,720,Path.Combine(directory,$"Workspace-{theme}.png"));
                                Render((FrameworkElement)account.Content,382,610,Path.Combine(directory,$"Settings-{theme}.png"));
                            }
                        }finally{account.Close();}
                    }catch(Exception ex){dialogError=ex; foreach(Window w in workspace.OwnedWindows)w.Close();}
                }));
                workspace.OpenFloatingDestination(LauncherDestination.Account);
                if(dialogError!=null)throw dialogError;
                workspace.Close();welcome.Close();
            }catch(Exception ex){error=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error!=null)throw error;
        Console.WriteLine("PASS local terms layout, gated OpenRouter stages, account and connection selector.");
        return Task.CompletedTask;
    }
    static void Render(FrameworkElement view,int w,int h,string path)
    {
        view.Measure(new Size(w,h));view.Arrange(new Rect(0,0,w,h));view.UpdateLayout();
        var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        var background=new DrawingVisual();
        using(var draw=background.RenderOpen()){draw.DrawRectangle(Window.GetWindow(view)?.Background ?? Appearance.Paint("Canvas"),null,new Rect(0,0,w,h));}
        bitmap.Render(background);bitmap.Render(view);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(path);png.Save(file);
    }
}
