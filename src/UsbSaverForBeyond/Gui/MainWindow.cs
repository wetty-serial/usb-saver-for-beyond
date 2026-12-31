using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace UsbSaverForBeyond;

/// <summary>The desktop window: fixed 1200 x 800, hides instead of closing, contains the page.</summary>
internal sealed class MainWindow : Window
{
    private bool _exiting;

    public MainWindow(MainPage page)
    {
        Title = "USB Saver for Beyond";
        Content = page;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Icon = AppIcon.ImageSource;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
    }

    internal MainPage Page => (MainPage)Content;

    /// <summary>Really closes the window, for the quit command; a plain Close only hides it.</summary>
    internal void CloseForExit()
    {
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_exiting)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        Hide();
    }
}
