using System.Windows;
using System.Windows.Controls;

namespace ShouTech.App.Views;

/// <summary>
/// Customer-facing display (second monitor): shows the live cart
/// lines and total while the cashier sells, with the terminal's
/// welcome text when the cart is empty. Opened only when the
/// terminal definition enables it; drag it to the customer screen.
/// </summary>
public sealed class PosCdW : BaseWin
{
    private readonly TextBlock _lines = new()
    {
        FontSize = 20,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBlock _total = new()
    {
        FontSize = 44,
        FontWeight = FontWeights.Bold,
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly TextBlock _welcome = new()
    {
        FontSize = 26,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center
    };

    public PosCdW(string title)
    {
        Title = title;
        Width = 720;
        Height = 520;
        MinWidth = 480;
        MinHeight = 320;
        var root = new DockPanel { Margin = new Thickness(24) };
        DockPanel.SetDock(_welcome, Dock.Top);
        root.Children.Add(_welcome);
        DockPanel.SetDock(_total, Dock.Bottom);
        root.Children.Add(_total);
        root.Children.Add(new ScrollViewer
        {
            Content = _lines,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        Content = root;
    }

    protected override void ApplyLocalizedText() { }

    /// <summary>Places the display on the non-primary monitor
    /// when Windows reports an extended desktop (second screen
    /// right or left of the till), instead of opening over the
    /// cashier and relying on a manual drag. Single-screen tills
    /// keep the default position; the cashier may still drag it
    /// afterwards and later updates never reposition it.</summary>
    public void PlaceOnCustomerScreen()
    {
        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualWidth = SystemParameters.VirtualScreenWidth;
        var primaryWidth = SystemParameters.PrimaryScreenWidth;
        if (virtualWidth <= primaryWidth + 1) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = virtualLeft < -1
            ? virtualLeft + 40
            : primaryWidth + 40;
        Top = 40;
    }

    public void ShowCart(string welcome, string lines, string total)
    {
        _welcome.Text = welcome;
        _lines.Text = lines;
        _total.Text = total;
    }
}
