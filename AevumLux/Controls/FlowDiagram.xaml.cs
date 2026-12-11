using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AevumLux.Controls;

/// <summary>
/// A sequence diagram from the Assets\Diagrams folder next to the app. The pictures are drawn by
/// tools/make-diagrams.py and have a white background of their own, so they read in both themes.
/// </summary>
public sealed partial class FlowDiagram : UserControl
{
    public FlowDiagram()
    {
        InitializeComponent();
        Loaded += (_, _) => Load();
    }

    /// <summary>File name under Assets\Diagrams.</summary>
    public string File { get; set; } = string.Empty;

    private void Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Diagrams", File);
        if (!System.IO.File.Exists(path))
        {
            // A missing picture should not stop the guide from showing.
            Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            return;
        }

        Picture.Source = new BitmapImage(new Uri(path));
    }
}
