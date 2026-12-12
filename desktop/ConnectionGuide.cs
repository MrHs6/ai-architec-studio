using System.Windows;

namespace Studio;

public partial class StudioWindow
{
    internal const string ConnectionGuideUrl = "https://ai-arch.ir/studio#connect";

    void OpenConnectionGuide(object sender, RoutedEventArgs e) => OpenLink(ConnectionGuideUrl);
}
