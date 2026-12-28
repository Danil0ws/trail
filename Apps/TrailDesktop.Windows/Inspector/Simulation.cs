using Microsoft.Win32;
using System.Globalization;
using System.Text.Json;

namespace TrailDesktop;

sealed partial class Shell
{
    sealed partial class ToolPage
    {
        static TextBox Input(string key, int maxLength = 255)
        {
            var box = new TextBox { MaxLength = maxLength };
            Name(box, T(key));
            return box;
        }

        public void Location()
        {
            var live = Slot();
            var latitude = Input("tools.latitude", 24);
            var longitude = Input("tools.longitude", 24);
            var apply = ActionButton("apply", () =>
            {
                if (!Coordinate(latitude.Text, 90, out var lat) || !Coordinate(longitude.Text, 180, out var lon))
                {
                    Message(T("tools.invalid_coordinates"));
                    return;
                }
                _ = Post("locations", new { deviceId, latitude = lat, longitude = lon });
            });
            var clear = Send("tools.restore_location", "locations/clear", () => new { deviceId });
            apply.IsEnabled = CanChange;
            Section(Slot(), T("tools.coordinates"),
                Row(T("tools.latitude"), latitude.Size(174, 32)),
                Row(T("tools.longitude"), longitude.Size(174, 32)),
                Row(clear, apply));
            Watch("location", data =>
            {
                var current = data.Str("state") == "set"
                    ? Display(data, "latitude") + ", " + Display(data, "longitude")
                    : T("tools.actual_location");
                Section(live, T("inspector.location"), Value(T("tools.coordinates"), current));
            });
        }

        static bool Coordinate(string input, double limit, out double value)
            => (double.TryParse(input, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                || double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                && Math.Abs(value) <= limit;

        public void Links()
        {
            var url = Input("deep_links.url", 8192);
            var label = Input("tools.link_name", 512);
            void Open(string address) => _ = Post("application-operations",
                new { deviceId, applicationId, operation = "open_url", url = address });
            var open = ActionButton("deep_links.open", () => Open(url.Text.Trim()));
            var save = Send("action.save", "saved-deep-links",
                () => new { applicationId, name = label.Text.Trim(), url = url.Text.Trim() });
            void Validate()
            {
                open.IsEnabled = CanChange && Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out _);
                save.IsEnabled = open.IsEnabled && !string.IsNullOrWhiteSpace(label.Text);
            }
            url.TextChanged += (_, _) => Validate();
            label.TextChanged += (_, _) => Validate();
            Validate();
            Section(Slot(), appName,
                Txt(T("deep_links.url"), 13, false, Muted).MarginOf(0, 6),
                Row(url.MarginOf(0, 0, 8), open),
                Txt(T("tools.link_name"), 13, false, Muted).MarginOf(0, 8),
                Row(label.MarginOf(0, 0, 8), save));
            var library = Slot();
            Watch("deepLinks", data =>
            {
                var rows = data.Items("links").Select(item =>
                {
                    var linkId = item.Str("id");
                    var launch = Btn(item.Str("name"), () => Open(item.Str("url")), item.Str("url"));
                    launch.IsEnabled = CanChange;
                    return Row(launch, Send("action.delete", "saved-deep-link-deletions", () => new { applicationId, linkId }));
                });
                Section(library, T("inspector.deep_links"), rows.ToArray());
            }, new { applicationId }, global: true);
        }

        void FileInput(string key, Action<string> select)
        {
            if (!CanChange) return;
            var dialog = new OpenFileDialog { Title = T(key), CheckFileExists = true };
            if (dialog.ShowDialog(shell.Window) == true && CanChange) select(dialog.FileName);
        }

        public void Camera()
        {
            var source = Slot();
            var health = Slot();
            Watch("camera", data =>
            {
                var runtime = data.Field("runtime");
                var current = runtime.Field("activeSource").Str("kind");
                var caption = T(current switch
                {
                    "image" => "tools.image",
                    "video" => "tools.video",
                    "webcam" => "tools.webcam",
                    _ => "none"
                });
                Section(health, T("inspector.camera"), Value(T("source"), caption),
                    Row(T("tools.restore"), Send("tools.off", "camera-clears", () => new { deviceId })));
            });
            if (applicationId == "") { RequireApp(); return; }
            Read("camera-descriptions", new { deviceId }, data =>
            {
                var description = data.Field("description");
                var supported = Values(description, "supportedSources");
                var coldBoot = Values(description, "requiresColdBoot");
                var choices = new List<UIElement>();
                foreach (var kind in supported.Where(k => k is "image" or "video"))
                {
                    var key = kind == "image" ? "tools.image" : "tools.video";
                    if (coldBoot.Contains(kind)) { choices.Add(Value(T(key), T("tools.requires_restart"))); continue; }
                    var choose = ActionButton("tools.choose_file", () =>
                        FileInput(key, path => _ = Post("camera-sources",
                            new { deviceId, applicationId, source = new { kind, path, fit = "contain" } })));
                    choose.IsEnabled = CanChange;
                    choices.Add(Row(T(key), choose));
                }
                if (supported.Contains("webcam") && !coldBoot.Contains("webcam"))
                {
                    var cameras = new StackPanel();
                    choices.Add(cameras.MarginOf(12, 9, 12, 9));
                    Watch("hostCameras", hosts =>
                    {
                        cameras.Children.Clear();
                        foreach (var camera in hosts.Field("catalog").Items("devices").Where(c => c.Flag("supported")))
                        {
                            var webcamId = camera.Str("id");
                            cameras.Children.Add(Row(camera.Str("name"), Send("tools.use", "camera-sources",
                                () => new { deviceId, applicationId, source = new { kind = "webcam", webcamId, fit = "contain" } })));
                        }
                        if (cameras.Children.Count == 0) cameras.Children.Add(ToolNote(T("tools.no_webcam")));
                    });
                }
                if (choices.Count == 0) choices.Add(ToolNote(T("tools.unavailable")).MarginOf(13, 10, 13, 10));
                Section(source, appName, choices.ToArray());
            });
        }

        public void Microphone()
        {
            var controls = Slot();
            var level = Slot();
            string[]? lastSources = null;
            var text = Input("tools.speech", 256);
            Watch("microphone", data =>
            {
                var sources = Values(data, "supportedSources");
                var current = data.Str("source");
                var source = T(current switch
                {
                    "off" => "tools.off",
                    "silence" => "tools.silence",
                    "host" => "tools.host",
                    "file" => "tools.audio",
                    "speech" => "tools.speech",
                    "unsupported" => "tools.unavailable",
                    _ => "tools.pending"
                });
                var meter = new ProgressBar { Minimum = 0, Maximum = 1, Height = 8, Width = 166 };
                Name(meter, T("tools.level"));
                if (data.Field("level") is { ValueKind: JsonValueKind.Number } value)
                {
                    meter.Value = value.GetDouble();
                    Section(level, T("inspector.microphone"), Value(T("source"), source), Row(T("tools.level"), meter));
                }
                else Section(level, T("inspector.microphone"), Value(T("source"), source));
                if (lastSources != null && lastSources.SequenceEqual(sources)) return;
                lastSources = sources;
                var rows = new List<UIElement>();
                if (sources.Length == 0)
                {
                    rows.Add(ToolNote(T("tools.unavailable")).MarginOf(12, 9, 12, 9));
                }
                else if (applicationId == "")
                {
                    RequireApp();
                    return;
                }
                else
                {
                    if (sources.Contains("silence"))
                        rows.Add(Row(T("tools.silence"), Send("tools.use", "microphone-sources",
                            () => new { deviceId, applicationId, source = "silence" })));
                    if (sources.Contains("host"))
                        rows.Add(Row(T("tools.host"), Send("tools.use", "microphone-sources",
                            () => new { deviceId, applicationId, source = "host" })));
                    if (sources.Contains("file"))
                    {
                        var file = ActionButton("tools.choose_file", () => FileInput("tools.audio", path =>
                            _ = Post("microphone-sources", new { deviceId, source = "file", applicationId, path })));
                        file.IsEnabled = CanChange;
                        rows.Add(Row(T("tools.audio"), file));
                    }
                    if (sources.Contains("speech"))
                        rows.Add(Row(text.MarginOf(0, 0, 7), Send("tools.speech", "microphone-sources",
                            () => new { deviceId, applicationId, source = "speech", text = text.Text })));
                    rows.Add(Row(T("tools.restore"), Send("tools.off", "microphone-sources", () => new { deviceId, source = "off" })));
                }
                Section(controls, appName.Length > 0 ? appName : T("source"), rows.ToArray());
            });
        }
    }
}
