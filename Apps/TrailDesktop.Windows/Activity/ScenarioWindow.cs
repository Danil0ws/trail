namespace TrailDesktop;

sealed partial class Shell
{
    static string StepProgress(string key, int current, int total) => T(key + " %lld %lld")
        .Replace("%1$lld", current.ToString()).Replace("%2$lld", total.ToString());

    static string StepTitle(JsonElement step) =>
        step.Str("title") is { Length: > 0 } title ? title : step.Str("summary");

    internal static string StepVerdict(JsonElement step) =>
        step.Str("code") == "cancelled" ? "cancelled" : step.Str("verdict");

    static FrameworkElement StepDisplay(JsonElement step, int number, bool compact = false)
    {
        string verdict = StepVerdict(step);
        bool active = verdict == "running";
        string color = verdict switch
        {
            "failed" => Critical, "passed" => Success, "running" => AccentText, _ => Muted
        };
        FrameworkElement prefix = verdict switch
        {
            "cancelled" => Icon("stop", 15, color),
            "failed" => Icon("error", 15, color),
            "passed" => Icon("success", 15, color),
            "running" => Icon("play", 15, color),
            _ => Txt(number.ToString(), 13, false, color)
        };
        string title = StepTitle(step);
        var text = Txt(title, compact ? 13 : 14, active, active ? AccentText : Ink);
        text.ToolTip = step.Str("summary");
        var left = Layers(prefix.Place(H.Center));
        left.Width = 26;
        var row = new DockPanel();
        DockPanel.SetDock(left, Dock.Left);
        row.Children.Add(left);
        row.Children.Add(text.MarginOf(5, 0, 6));
        var background = Box(row, active ? Hover : null, 4);
        background.MinHeight = compact ? 29 : 40;
        if (step.Field("line").ValueKind == JsonValueKind.Number)
            background.ToolTip = T("scenario.line %lld").Replace("%lld", step.Field("line").ToString());
        if (!compact && verdict == "cancelled")
            return Stack(background, Txt(T("scenario.result.stopped"), 13, false, Muted).MarginOf(31, 0, 8, 10));
        if (compact || verdict != "failed") return background;
        var reason = step.Str("code") switch
        {
            "assertion_failed" or "sync_timeout" => T("scenario.failure.not_found"),
            _ => T("scenario.result.failed")
        };
        return Stack(background, Txt(reason, 13, false, Critical).MarginOf(31, 0, 8, 10));
    }

    static int StepIndex(JsonElement[] steps)
    {
        int index = Array.FindIndex(steps, step => step.Str("verdict") is "running" or "failed" or "pending");
        return index >= 0 ? index : Math.Max(0, steps.Length - 1);
    }

    FrameworkElement RunBar()
    {
        var run = CurrentRun;
        var steps = run.Items("steps").ToArray();
        int index = StepIndex(steps);
        var content = new DockPanel();
        var preview = Stack();
        if (expandedSteps)
        {
            int first = Math.Clamp(index - 1, 0, Math.Max(0, steps.Length - 4));
            for (int i = first; i < Math.Min(steps.Length, first + 4); i++)
                preview.Children.Add(StepDisplay(steps[i], i + 1, true));
            preview.Children.Add(Rule().MarginOf(0, 3, 0, 0));
        }
        var stop = Btn(T("scenario.stop"), () => _ = StopRunAsync(run), T("scenario.pill.stop_help"));
        var expand = Tool(expandedSteps ? "exit-full-screen" : "full-screen",
            T(expandedSteps ? "scenario.pill.collapse" : "scenario.pill.expand"), () =>
            {
                expandedSteps = !expandedSteps;
                Mirror();
            });
        expand.MinWidth = 32;
        expand.Padding = new Thickness(0);
        var actions = Line(Tool("window", T("scenario.pill.open"), () => ViewRun(run)),
            expand, Rule(true).Size(1, 16).Place(H.Center), stop);
        var count = Txt(StepProgress("scenario.pill.count", index + 1, steps.Length), 13, true, Muted);
        var label = new DockPanel();
        var icon = Icon("scenario", 18, AccentText).MarginOf(8, 0, 6);
        DockPanel.SetDock(icon, Dock.Left);
        label.Children.Add(icon);
        DockPanel.SetDock(count, Dock.Right);
        label.Children.Add(count.MarginOf(4, 0, 3));
        if (!expandedSteps && steps.Length > 0)
        {
            var current = Txt(StepTitle(steps[index]), 13);
            current.ToolTip = steps[index].Str("summary");
            label.Children.Add(current);
        }
        var bottom = Pair(label, actions);
        bottom.Height = 42;
        DockPanel.SetDock(bottom, Dock.Bottom);
        content.Children.Add(bottom);
        if (expandedSteps) content.Children.Add(Scroll(preview));
        var canvas = new Canvas { Height = 44, MaxWidth = 520 };
        var surface = Box(content.MarginOf(4, expandedSteps ? 5 : 0, 4), "ControlSolidFillColorDefaultBrush", 8, Edge);
        surface.MaxHeight = expandedSteps ? 176 : 44;
        Name(surface, T("scenario.pill.label %@").Replace("%@", run.Field("scenario").Str("name")));
        Canvas.SetBottom(surface, 0);
        canvas.Children.Add(surface);
        canvas.SizeChanged += (_, e) => surface.Width = e.NewSize.Width;
        return canvas;
    }

    static StackPanel ScenarioSteps(JsonElement[] steps)
    {
        var rows = Stack();
        for (int i = 0; i < steps.Length; i++) rows.Children.Add(StepDisplay(steps[i], i + 1));
        var card = Box(rows.MarginOf(10, 4, 10, 4), CardFill, 6, Edge);
        return Stack(Txt(T("scenario.steps") + "  ·  " + steps.Length, 14, true).MarginOf(0, 18, 0, 7), card);
    }

    static void ShowDiagnostics(StackPanel items, JsonElement validation)
    {
        foreach (var issue in validation.Items("diagnostics"))
        {
            var line = issue.Field("line");
            var column = issue.Field("column");
            if (line.ValueKind == JsonValueKind.Number && line.TryGetInt32(out int row) &&
                column.ValueKind == JsonValueKind.Number && column.TryGetInt32(out int position))
                items.Children.Add(Txt(StepProgress("scenario.place", row, position), 14, true).MarginOf(0, 15, 0, 5));
            string action = issue.Str("code") switch
            {
                "missingTool" => "scenario.error.missing_action",
                "undeclaredVariable" => "scenario.badVariable",
                "tooLarge" => "scenario.limit",
                "unknownTool" => "scenario.badAction",
                _ => "scenario.badSyntax"
            };
            var problem = Txt(T(action));
            problem.TextWrapping = TextWrapping.Wrap;
            items.Children.Add(Box(Pair(problem, Icon("error", 18, Critical)).MarginOf(12, 10, 12, 10), CardFill, 6, Edge));
        }
        items.Children.Add(Txt(T("scenario.errors.footer"), 13, false, Muted).MarginOf(0, 10));
    }

    // Keep typed values in the controls. Secrets stay out of the step list and result.
    static void VariableFields(ScenarioPage page, StackPanel items, JsonElement summary, Button run)
    {
        var variables = summary.Items("variables").ToArray();
        if (variables.Length == 0) return;
        var fields = Stack();
        var required = new List<Func<string>>();
        var values = page.Fields.ToDictionary(entry => entry.Key, entry => entry.Value());
        page.Fields.Clear();
        bool enabled = run.IsEnabled;
        void Check() => run.IsEnabled = enabled && required.All(get => get().Length > 0);
        foreach (var variable in variables)
        {
            string key = variable.Str("name");
            var value = values.GetValueOrDefault(key, "");
            Control field;
            if (variable.Flag("secret"))
            {
                var password = new PasswordBox { Password = value };
                password.PasswordChanged += (_, _) => Check();
                page.Fields[key] = () => password.Password;
                field = password;
            }
            else
            {
                var input = new TextBox { Text = value };
                input.TextChanged += (_, _) => Check();
                page.Fields[key] = () => input.Text;
                field = input;
            }
            if (variable.Flag("required")) required.Add(page.Fields[key]);
            field.Width = 192;
            Name(field, key);
            fields.Children.Add(Pair(Txt(key), field).MarginOf(12, 7, 12, 7));
        }
        Check();
        items.Children.Add(Txt(T("scenario.variables"), 14, true).MarginOf(0, 16, 0, 6));
        items.Children.Add(Box(fields, CardFill, 6, Edge));
    }

    void RenderScenario(ScenarioPage page)
    {
        page.Panel.Title = page.Title;
        var summary = page.Validation.Field("summary");
        var steps = page.Run.Str("id").Length == 0 ? summary.Items("stepCalls").ToArray() : page.Run.Items("steps").ToArray();
        var items = Stack().MarginOf(20, 14, 20, 20);
        var heading = Txt(page.Title, 19, true);
        heading.ToolTip = page.FileName;
        items.Children.Add(Pair(heading, Txt(summary.Str("app") is { Length: > 0 } id ? id : page.Run.Str("app"), 12, false, Muted)));
        if (page.Error != null)
        {
            var message = Txt(page.Error, 14, false, Critical).MarginOf(0, 12);
            message.TextWrapping = TextWrapping.Wrap;
            items.Children.Add(message);
        }
        var targets = FittingDevices(page).ToList();
        int index = targets.FindIndex(d => d.Id == page.Target);
        var target = index < 0 ? null : targets[index];
        WatchScenarioApps(page, target);
        bool missingApp = page.Installed != null && !page.Installed.Contains(summary.Str("app"));
        var choose = Choose(T("scenario.device"), targets.Select(d => d.Name), index, i =>
        {
            page.Target = targets[i].Id;
            page.Run = default;
            RenderScenario(page);
        }, 242);
        choose.ToolTip = target?.Name;
        choose.IsEnabled = !page.Busy && !page.Active && page.File != null;
        var submit = page.Active ? ActionButton("scenario.stop", () => _ = StopRunAsync(page.Run)) :
            ActionButton("scenario.run", () =>
            {
                if (target == null) return;
                var env = page.Fields.Where(pair => pair.Value().Length > 0)
                    .ToDictionary(pair => pair.Key, pair => pair.Value());
                _ = StartRunAsync(page, target, env);
            }, true);
        var valid = page.Validation.Flag("valid");
        bool busy = target != null && latestRuns.GetValueOrDefault(target.Id).Str("verdict") == "running";
        submit.IsEnabled = activity != null && !page.Busy &&
            (page.Active || (valid && target is { Eligible: true, Agent: false } && !busy && !missingApp && page.Error == null));
        if (page.File != null && !page.Busy && !page.Active)
        {
            items.Children.Add(Tool("restart", T("scenario.reload"), () => _ = ValidateFileAsync(page), true).Place(H.Left));
            if (!valid && page.Error == null) ShowDiagnostics(items, page.Validation);
            if (valid)
            {
                string? reason = target switch
                {
                    null => T("scenario.noDevice"),
                    { Occupied: true } => T("scenario.other_trail %@").Replace("%@", target.Name),
                    { On: false } => T("scenario.notice.off %@").Replace("%@", target.Name),
                    _ when busy => T("scenario.notice.busy %@").Replace("%@", target.Name),
                    { Agent: true } or { Eligible: false } => T("scenario.otherClient"),
                    _ when missingApp => T("scenario.notice.no_app %@").Replace("%@", target.Name),
                    _ => null
                };
                if (reason != null)
                {
                    var notice = Txt(reason);
                    notice.TextWrapping = TextWrapping.Wrap;
                    var info = Stack(notice).MarginOf(14, 12, 14, 12);
                    if (target is { On: false, Physical: false })
                        info.Children.Add(ActionButton("scenario.turn_on", () => _ = StartScenarioDeviceAsync(page, target)).Place(H.Left).MarginOf(0, 8));
                    items.Children.Add(Box(info, CardFill, 6, Edge).MarginOf(0, 14));
                }
                VariableFields(page, items, summary, submit);
            }
        }
        if (steps.Length > 0) items.Children.Add(ScenarioSteps(steps));
        string result = page.Busy ? T("scenario.starting") : page.Run.Str("verdict") switch
        {
            "running" => StepProgress("scenario.progress", StepIndex(steps) + 1, steps.Length),
            "failed" => T("scenario.result.failed_at %lld").Replace("%lld", (StepIndex(steps) + 1).ToString()),
            "passed" => T("scenario.result.passed"),
            "cancelled" => T("scenario.result.stopped"),
            _ => ""
        };
        var status = Txt(result, 13, true, page.Run.Str("verdict") == "failed" ? Critical : Muted);
        var controls = Line(choose, submit.MarginOf(10));
        if (page.File == null && !page.Active) controls.Visibility = Visibility.Collapsed;
        var footer = Pair(status, controls).MarginOf(16, 12, 16, 12);
        var body = new DockPanel();
        var bottom = Stack(Rule(), footer);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);
        body.Children.Add(Scroll(items).Fill(Layer));
        page.Panel.Content = body;
    }
}
