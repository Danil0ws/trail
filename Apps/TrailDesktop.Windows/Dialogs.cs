using Microsoft.Win32;
using System.Windows.Controls.Primitives;

namespace TrailDesktop;

sealed partial class Shell
{
    IInputElement? focus;
    bool drawerNav, restoreDetached;
    void Dismiss()
    {
        if (!overlay.IsVisible) return;
        settingsTab = null;

        if (drawerTools != null) { drawerTools = null; RefreshInspector(); }
        if (drawerNav) { drawerNav = false; Navigation(); }
        overlay.Visibility = Visibility.Collapsed;
        overlay.Children.Clear(); nav.IsEnabled = mainArea.IsEnabled = true;
        if (focus != null) Keyboard.Focus(focus);
        focus = null;
        if (restoreDetached) { restoreDetached = false; detached?.Show(); }
    }
    void Present(FrameworkElement page)
    {
        if (!overlay.IsVisible) focus = Keyboard.FocusedElement;
        overlay.Children.Clear();
        var dim = Box(null, "SmokeFillColorDefaultBrush");
        dim.MouseDown += (_, e) => { Dismiss(); e.Handled = true; };
        overlay.Children.Add(dim); overlay.Children.Add(page);
        nav.IsEnabled = mainArea.IsEnabled = false;
        overlay.Visibility = Visibility.Visible;
        KeyboardNavigation.SetTabNavigation(page, KeyboardNavigationMode.Cycle);
        page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
    void Dialog(string title, UIElement content, Button? action = null, double width = 434)
    {
        Dismiss();
        if (detached?.IsVisible == true) { detached.Hide(); restoreDetached = true; }
        var top = Txt(title, 20, true).MarginOf(23, 20, 23, 10);
        var cancel = ActionButton(action == null ? "action.close" : "action.cancel", Dismiss);
        cancel.MinWidth = 96;
        var buttons = Line().Place(H.Right).MarginOf(18, 14, 20, 14);
        if (action != null) { action.IsDefault = true; buttons.Children.Add(action.MarginOf(0, 0, 8)); }
        buttons.Children.Add(cancel);
        var section = new DockPanel();
        var foot = Stack(Rule(), buttons);
        DockPanel.SetDock(foot, Dock.Bottom);
        section.Children.Add(foot);
        section.Children.Add(Above(top, Scroll(Box(content).MarginOf(23, 4, 23, 22))));
        var card = Box(section, "SolidBackgroundFillColorSecondaryBrush", 8, Edge).Place(H.Center);
        card.Width = width; card.Margin = new Thickness(8);
        Present(card);
    }

    void ShowDevices()
    {
        Dismiss();
        Navigation(true);
        var panel = nav.Children[0]; nav.Children.Remove(panel);
        drawerNav = true;
        var pane = Box(panel, Base).Place(H.Left, V.Stretch); pane.Width = 280;
        Present(pane); search.Focus();
    }
    void ShowTools()
    {
        Dismiss(); drawerTools = new Grid(); RefreshInspector();
        var pane = Box(drawerTools, Base).Place(H.Right, V.Stretch); pane.Width = 452;
        Present(pane);
    }
}
