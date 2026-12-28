using System.Windows.Media.Animation;

namespace TrailDesktop;

// A device another Trail on this computer drives: watched until the person takes it over.
sealed partial class Shell
{
    // How a person tells that Trail apart: the worktree it was built in, or its data folder.
    internal static string HolderName(string executable, string dataHome, string profile)
    {
        char[] separators = ['\\', '/'];
        var parts = executable.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        int target = Array.LastIndexOf(parts, "target");
        if (target >= 2 && parts[target - 1] == "rust") return parts[target - 2];
        bool own = profile.Length > 0 && dataHome.StartsWith(profile, StringComparison.OrdinalIgnoreCase) &&
            (dataHome.Length == profile.Length || separators.Contains(dataHome[profile.Length]));
        var folder = own ? "~" + dataHome[profile.Length..] : dataHome;
        return folder.Length <= 40 ? folder : string.Join('\\', dataHome.Split(separators, StringSplitOptions.RemoveEmptyEntries).TakeLast(2));
    }

    async void TakeOver(Device d)
    {
        if (!d.Held || !devices.Contains(d)) return;
        var ct = d.Token;
        var holder = d.HolderKey;
        d.TakingOver = true;
        if (d == device)
        {
            // The last picture stays under the notice while the other Trail lets go.
            var (picture, rotation) = (display.Source, turns);
            StopStream();
            display.Source = picture;
            turns = rotation;
        }
        Refresh();
        Exception? failure = null;
        try
        {
            await d.Api.PostAsync("/v0/device-takeovers", new { deviceId = d.Id }, ct);
            // The device list may still name the previous holder for a moment.
            if (d.HolderKey == holder) d.Released = holder;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception error) { failure = error; }
        d.TakingOver = false;
        if (!devices.Contains(d)) return;
        if (d == device) Select(d, true);
        else Devices(Compact && !drawerNav);
        if (failure == null) return;
        var text = Txt(ErrorText(failure));
        text.TextWrapping = TextWrapping.Wrap;
        Dialog(d.Name, text, ActionButton("retry", () => { Dismiss(); TakeOver(d); }, true));
    }

    Button? takeButton;
    FrameworkElement? holderPill;

    // Whoever holds the device sits where the controls were: an agent, or another Trail.
    FrameworkElement HolderControls(string name, string icon, string brush, Action take, FrameworkElement? capture)
    {
        var sentence = T("control.agent_using %@").Replace("%@", name);
        var label = Txt(sentence, 14, false, Muted).MarginOf(6);
        var who = Line(Icon(icon, 20, brush), label).MarginOf(9, 0, 9);
        who.ToolTip = sentence;
        var button = Btn(Txt(T("control.take_over"), 14, true, AccentText), take, T("control.take_over"));
        button.Height = 36;
        button.Padding = new Thickness(10, 0, 10, 0);
        button.ToolTip = T("control.take_over_help");
        var pill = ControlPill(who, Rule(true).Size(1, 16).Place(H.Center), button.MarginOf(3));
        Name(pill, sentence);
        pill.RenderTransform = new TranslateTransform();
        (takeButton, holderPill) = (button, pill);
        var bar = capture == null ? Line(pill) : Line(pill, capture);
        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        bar.Measure(unlimited);
        double full = bar.DesiredSize.Width, rest = full - label.DesiredSize.Width;
        var shortName = Txt(name);
        shortName.Measure(unlimited);
        double compact = rest + shortName.DesiredSize.Width + 6;
        var host = new Grid { Height = 44 };
        host.Children.Add(bar.Place(H.Center));
        host.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            label.Text = width >= full ? sentence : name;
            label.Visibility = width >= compact || width >= rest + 85 ? Visibility.Visible : Visibility.Collapsed;
            label.MaxWidth = width >= full ? double.PositiveInfinity : Math.Max(0, width - rest - 6);
            if (capture != null) capture.Visibility = width >= rest || Recording ? Visibility.Visible : Visibility.Collapsed;
        };
        return host;
    }

    // A press on a screen that takes no input points at Take Over.
    void Nudge()
    {
        if (takeButton == null || holderPill?.IsVisible != true) return;
        var flash = new SolidColorBrush(((SolidColorBrush)Application.Current.FindResource(Accent)).Color);
        takeButton.Background = flash;
        flash.BeginAnimation(Brush.OpacityProperty, new DoubleAnimationUsingKeyFrames
        {
            KeyFrames =
            {
                new LinearDoubleKeyFrame(.22, TimeSpan.Zero),
                new LinearDoubleKeyFrame(.22, TimeSpan.FromMilliseconds(450)),
                new LinearDoubleKeyFrame(0, TimeSpan.FromMilliseconds(730))
            }
        });
        if (!SystemParameters.ClientAreaAnimation) return;
        var shake = new DoubleAnimationUsingKeyFrames();
        int step = 0;
        foreach (double x in new[] { 0, 4, -3, 2, -1, 0 })
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(x, TimeSpan.FromMilliseconds(64 * step++)));
        holderPill.RenderTransform.BeginAnimation(TranslateTransform.XProperty, shake);
    }
}
