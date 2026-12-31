using System.ComponentModel;
using System.Reflection;
using System.Windows;

namespace UsbSaverForBeyond.Tests;

public sealed class WindowTests
{
    [StaFact]
    public void Window_is_fixed_and_hides_instead_of_closing()
    {
        var page = Gui.NewPage(new FakeEngine());
        var window = new MainWindow(page);
        Assert.Equal("USB Saver for Beyond", window.Title);
        Assert.Equal(ResizeMode.NoResize, window.ResizeMode);
        Assert.Equal(SizeToContent.WidthAndHeight, window.SizeToContent);
        Assert.Same(page, window.Content);
        Assert.Same(page, window.Page);
        Assert.NotNull(window.Icon);

        var closing = new CancelEventArgs();
        typeof(MainWindow).GetMethod("OnClosing", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [closing]);
        Assert.True(closing.Cancel);
    }
}
