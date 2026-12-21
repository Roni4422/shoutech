using System.Windows;
using System.Windows.Controls.Ribbon;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// Shared root for secondary WPF windows that need the live ERP shell context
/// without the work-window behavior supplied by BaseWin.
/// Startup and transient windows derive from this type.
/// </summary>
public abstract class ShellWin : Window
{
    protected ShellWin()
    {
        ShellContext.ApplyToWindow(this);
    }
}

/// <summary>
/// Shared root for the main ribbon shell. RibbonWindow is required by the
/// WPF Ribbon control, so the main shell uses this parallel central root.
/// </summary>
public abstract class ShellRibbonWin : RibbonWindow
{
    protected ShellRibbonWin()
    {
        ShellContext.ApplyToWindow(this);
    }
}
