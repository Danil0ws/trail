namespace TrailDesktop;

sealed partial class Shell
{
    void SetupPage(StackPanel body)
    {
        if (client == null)
        {
            body.Children.Add(Txt(connectionIssue ?? T("connection.wait")).MarginOf(0, 12));
            if (!connecting) body.Children.Add(ActionButton("retry", () => { Dismiss(); Connect(); }).Place(H.Left));
            return;
        }
        var state = Stack();
        var feed = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        state.Unloaded += (_, _) => { feed.Cancel(); feed.Dispose(); };
        body.Children.Add(state);
        _ = SetupFeedAsync(client, state, feed.Token);
    }

    async Task SetupFeedAsync(TrailClient api, StackPanel panel, CancellationToken ct)
    {
        try
        {
            panel.Children.Add(new ProgressBar { IsIndeterminate = true });
            await api.ObserveAsync([new { topic = "platformSetup" }], message =>
            {
                var snapshot = message.Field("value");
                if (ct.IsCancellationRequested || snapshot.ValueKind != JsonValueKind.Object) return;
                panel.Children.Clear();
                foreach (var item in snapshot.Items("platforms").Where(p => p.Str("platform") == "android"))
                    DrawAndroid(api, panel, item, ct);
                if (panel.Children.Count == 0) panel.Children.Add(Txt(T("unsupported")));
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            panel.Children.Clear();
            panel.Children.Add(Txt(ErrorText(ex)));
        }
    }

    void DrawAndroid(TrailClient api, StackPanel panel, JsonElement entry, CancellationToken ct)
    {
        bool ready = entry.Str("status") == "ready";
        var heading = Txt(T(ready ? "settings.platforms.status.ready" : "settings.platforms.status.not_configured"), 13, false,
            ready ? Success : Muted);
        panel.Children.Add(Pair(Line(Icon("android-phone"), Txt(T("settings.platforms.android"), 16, true).MarginOf(10)), heading));
        var tools = entry.Field("toolchain");
        if (tools.Str("name") != "")
            panel.Children.Add(Txt((tools.Str("name") + " " + tools.Str("version")).Trim(), 13, false, Muted).MarginOf(0, 10));
        var system = entry.Field("system");
        if (system.Str("name").Length > 0) panel.Children.Add(Txt(system.Str("name") + " " + system.Str("version")));
        panel.Children.Add(Rule().MarginOf(0, 14, 0, 14));

        var job = entry.Field("job");
        var phase = job.Str("phase");
        if (phase.Length != 0 && job.Str("outcome") == "")
        {
            var progress = new ProgressBar { Height = 6, IsIndeterminate = true };
            if (job.Field("bytesTotal").ValueKind == JsonValueKind.Number && job.Field("bytesTotal").GetInt64() > 0)
            {
                progress.IsIndeterminate = false;
                progress.Maximum = job.Field("bytesTotal").GetInt64();
                progress.Value = job.Field("bytesDone").GetInt64();
            }
            var cancel = ActionButton("action.cancel", () => _ = SetupActionAsync(api,
                "/v0/platform-setup-cancellations", new { platform = "android" }, ct));
            panel.Children.Add(Pair(Txt(LabelOrDefault("setup.phase." + phase, "tools.pending")), cancel));
            panel.Children.Add(progress.MarginOf(0, 14));
            return;
        }
        if (job.Str("outcome") == "failed") panel.Children.Add(Txt(T("setup.failed"), 14, true, Critical));
        if (entry.Str("status") is "checking" or "unsupported")
        {
            panel.Children.Add(Txt(T(entry.Str("status") == "checking" ? "connection.wait" : "unsupported")));
            return;
        }

        var steps = entry.Items("plan").ToArray();
        foreach (var step in steps)
        {
            var description = Line(Icon("chevron-right", 14), Txt(LabelOrDefault("setup.step." + step.Str("kind"), "unsupported")).MarginOf(8));
            var size = step.Field("downloadBytes");
            panel.Children.Add(Pair(description, Txt(size.ValueKind == JsonValueKind.Number ?
                (size.GetDouble() / (1024 * 1024)).ToString("N0") + " MiB" : "", 13, false, Muted)).MarginOf(0, 6));
            if (step.Field("blockedBy").ValueKind == JsonValueKind.Object)
            {
                panel.Children.Add(Txt(T("setup.blocked"), 13, false, Critical));
                return;
            }
        }

        var catalog = entry.Field("catalog");
        var systems = catalog.Items("systems").Where(s => s.Str("unsupportedReason") == "").ToArray();
        var models = catalog.Items("models").ToArray();
        var custom = ready && systems.Length > 0 && models.Length > 0;
        ComboBox? version = null, model = null;
        JsonElement[] supported = [];
        var label = new TextBox { MaxLength = 64 };
        if (custom)
        {
            panel.Children.Add(Txt(T("sidebar.add_device"), 15, true).MarginOf(0, 0, 0, 14));
            Name(label, T("new_device.field.name"));
            void Models(int i)
            {
                var allowed = systems[i].Items("modelIds").Select(n => n.GetString()).ToHashSet();
                supported = models.Where(m => allowed.Count == 0 || allowed.Contains(m.Str("id"))).ToArray();
                model!.ItemsSource = supported.Select(m => m.Str("name")).ToArray();
                if (supported.Length != 0) model.SelectedIndex = 0;
            }
            model = Choose(T("info.model"), [], -1, _ => { });
            version = Choose(T("info.system"), systems.Select(s => s.Str("version")),
                Math.Max(0, Array.FindIndex(systems, s => s.Flag("installed"))), Models);
            Models(version.SelectedIndex);
            panel.Children.Add(Pair(Txt(T("info.model")), model));
            panel.Children.Add(Pair(Txt(T("info.system")), version).MarginOf(0, 10, 0, 8));
            panel.Children.Add(Txt(T("new_device.field.name")));
            panel.Children.Add(label.MarginOf(0, 6, 0, 12));
        }
        if (ready && !custom) return;

        var licenses = entry.Items("licenses").Where(l => !l.Flag("accepted")).Select(l => l.Str("id")).ToArray();
        var checks = new List<CheckBox>();
        var submit = ActionButton(custom ? "new_device.create" : "setup.install", () => { }, true);
        void Enable() => submit.IsEnabled = checks.All(c => c.IsChecked == true) &&
            (!custom || model!.SelectedIndex >= 0 && version!.SelectedIndex >= 0);
        foreach (var id in licenses)
        {
            var accept = new CheckBox { Content = T("setup.accept") };
            accept.IsEnabled = false;
            accept.Click += (_, _) => Enable();
            var read = Btn(id, async () =>
            {
                try
                {
                    var license = await api.GetAsync("/v0/platform-setup-licenses/" + Uri.EscapeDataString(id), ct);
                    if (ct.IsCancellationRequested) return;
                    var text = new TextBox { Text = license.Str("text"), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                        Height = 198, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                    panel.Children.Insert(panel.Children.IndexOf(accept), text);
                    accept.IsEnabled = text.Text.Length > 0;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex) { if (!ct.IsCancellationRequested) Notify(ErrorText(ex)); }
            });
            checks.Add(accept);
            panel.Children.Add(read.Place(H.Left));
            panel.Children.Add(accept.MarginOf(0, 4, 0, 12));
        }

        if (model != null) model.SelectionChanged += (_, _) => Enable();
        submit.Click += (_, _) =>
        {
            if (ct.IsCancellationRequested) return;
            var payload = new Dictionary<string, object> { ["platform"] = "android", ["confirm"] = true };
            if (licenses.Length > 0) payload["acceptedLicenses"] = licenses;
            if (custom)
            {
                payload["model"] = supported[model!.SelectedIndex].Str("id");
                var systemChoice = systems[version!.SelectedIndex];
                payload["systemVersion"] = systemChoice.Str("build") is { Length: > 0 } build ? build : systemChoice.Str("version");
                if (label.Text.Trim().Length != 0) payload["deviceName"] = label.Text.Trim();
            }
            var details = Txt(T("setup.confirm"), 14);
            details.TextWrapping = TextWrapping.Wrap;
            Dialog(T(custom ? "new_device.create" : "setup.install"), details,
                ActionButton(custom ? "new_device.create" : "setup.install", () =>
                {
                    SettingsPage(1);
                    _ = SetupActionAsync(api, "/v0/platform-setup-jobs", payload, Lifetime);
                }, true));
        };
        Enable();
        panel.Children.Add(submit.Place(H.Right).MarginOf(0, 12));
    }

    async Task SetupActionAsync(TrailClient api, string path, object request, CancellationToken ct)
    {
        try { await api.PostAsync(path, request, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { if (!ct.IsCancellationRequested) Notify(ErrorText(error)); }
    }
}
