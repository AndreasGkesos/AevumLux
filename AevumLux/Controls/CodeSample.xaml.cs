using AevumLux.Core.Helpers;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace AevumLux.Controls;

/// <summary>
/// A block of code with a Copy button: either a sample file from the Guides folder next to the app, or
/// text given directly. The files are the projects under samples/, so what is shown was compiled and run.
/// </summary>
public sealed partial class CodeSample : UserControl
{
    public CodeSample()
    {
        InitializeComponent();
        Loaded += (_, _) => Load();
        ActualThemeChanged += (_, _) => Show();
    }

    /// <summary>The line above the code.</summary>
    public string Caption { get; set; } = string.Empty;

    /// <summary>Path under the Guides folder; leave empty to show <see cref="Text"/>.</summary>
    public string File { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    private string _code = string.Empty;

    private void Load()
    {
        CaptionBlock.Text = Caption;
        if (File.Length == 0)
        {
            _code = Text;
        }
        else
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Guides", File);
            try
            {
                _code = System.IO.File.ReadAllText(path).TrimEnd();
            }
            catch (IOException ex)
            {
                _code = $"The sample couldn't be read: {ex.Message}";
            }
        }

        Show();
    }

    private void Show()
    {
        // The same colours Visual Studio uses, for a light and a dark background.
        var dark = ActualTheme == ElementTheme.Dark;
        Code.Inlines.Clear();
        foreach (var (value, kind) in CodeHighlighter.Split(_code.Replace("\r\n", "\n"), File))
        {
            var run = new Run { Text = value };
            var colour = kind switch
            {
                CodeTokenKind.Comment => dark ? (106, 153, 85) : (0, 128, 0),
                CodeTokenKind.Text => dark ? (206, 145, 120) : (163, 21, 21),
                CodeTokenKind.Keyword => dark ? (86, 156, 214) : (0, 0, 255),
                CodeTokenKind.Number => dark ? (181, 206, 168) : (9, 134, 88),
                _ => ((int, int, int)?)null,
            };
            if (colour is var (r, g, b))
                run.Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, (byte)r, (byte)g, (byte)b));
            Code.Inlines.Add(run);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(_code);
        Clipboard.SetContent(package);
    }
}
