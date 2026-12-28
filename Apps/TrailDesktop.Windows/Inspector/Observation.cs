using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;

namespace TrailDesktop;

sealed partial class Shell
{
    sealed partial class ToolPage
    {
        void Follow(string path, object hello, Action<JsonElement> receive, CancellationToken ct)
        {
            _ = Run(() => target.Api.FollowAsync("/v0/" + path, hello, data =>
            {
                if (ct.IsCancellationRequested) return;
                switch (data.Str("type"))
                {
                    case "network.events.error":
                    case "logs.error":
                        throw data.Failure();
                    case "network.events.closed":
                    case "logs.closed":
                        Message(T("tools.stream_closed"));
                        break;
                    case "network.events.dropped":
                    case "logs.dropped":
                        Message(T("tools.dropped"));
                        break;
                    default:
                        receive(data);
                        break;
                }
            }, ct), ct);
        }

        ListBox EventList(string title, ObservableCollection<string> lines)
        {
            var list = new ListBox
            {
                ItemsSource = lines, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12, HorizontalContentAlignment = H.Left
            };
            Name(list, title);
            var clear = Tool("trash", T("log.clear"), () => lines.Clear());
            var heading = Pair(Txt(title, 14, true), clear);
            form.Children.Add(heading.MarginOf(0, 12));
            return list;
        }

        static void Append(ObservableCollection<string> lines, string value)
        {
            const int maxLines = 500;
            if (lines.Count == maxLines) lines.RemoveAt(0);
            lines.Add(value.Length > 4096 ? value[..4096] + "…" : value);
        }

        public void Logs()
        {
            var lines = new ObservableCollection<string>();
            var list = EventList(T("inspector.logs"), lines);
            form.Children.Add(list);
            FitList(list);
            var scope = applicationId == "" ? "device" : "application";
            var open = new
            {
                version = new { major = TrailClient.ProtocolMajor, minor = TrailClient.ProtocolMinor }, type = "logs.follow", requestId = Guid.NewGuid().ToString(),
                deviceId, clientKind = "desktop", clientInstanceId = target.Api.InstanceId, scope,
                applicationId = applicationId == "" ? null : applicationId
            };
            Follow("log-follows", open, frame =>
            {
                if (frame.Str("type") != "logs.entry") return;
                var item = frame.Field("entry");
                var label = item.Str("tag");
                Append(lines, label.Length == 0 ? item.Str("message") : label + "   " + item.Str("message"));
            }, token);
        }

        public void Crashes()
        {
            var reports = Slot();
            var records = new Dictionary<string, JsonElement>();
            bool Filter(JsonElement crash) => crash.Str("deviceId") == deviceId &&
                (applicationId.Length == 0 || crash.Str("applicationId") == applicationId);
            void Render()
            {
                reports.Children.Clear();
                if (records.Count == 0)
                {
                    var empty = Stack(Icon("success", 38, Success), Txt(T("crashes.empty.title"), 17, true).MarginOf(0, 12));
                    reports.Children.Add(empty.Place(H.Center).MarginOf(0, 65));
                    return;
                }
                foreach (var item in records.Values.OrderByDescending(c => c.Field("occurredAt").Timestamp()).Take(50))
                {
                    var frameRows = item.Items("frames").Select(frame => frame.Str("symbol"))
                        .Where(name => name.Length > 0).Select(x => ToolNote(x).MarginOf(8, 4, 8, 4));
                    var date = item.Field("occurredAt").Timestamp()?.LocalDateTime.ToString("g", LanguageCulture);
                    var stack = new Expander { Header = date ?? T("tools.unknown"), Content = Stack(frameRows.ToArray()) };
                    var slot = Stack();
                    reports.Children.Add(slot);
                    Section(slot, item.Str("processName"), ToolNote(item.Str("message")).MarginOf(13, 8, 13, 8), stack);
                }
            }
            void Receive(JsonElement message)
            {
                if (token.IsCancellationRequested) return;
                if (message.Str("type") == "observe.subscribed" || message.Str("type") == "observe.dropped")
                {
                    object query = applicationId == "" ? new { deviceId } : new { deviceId, applicationId };
                    Read("crashes/query", query, reply =>
                    {
                        foreach (var crash in reply.Items("crashes")) records.TryAdd(crash.Str("id"), crash);
                        Render();
                    });
                    return;
                }
                var update = message.Field("event").Field("crash");
                if (!Filter(update)) return;
                records[update.Str("id")] = update;
                if (records.Count > 100) records.Remove(records.Values.MinBy(c => c.Field("occurredAt").Timestamp()).Str("id"));
                Render();
            }
            _ = Run(() => target.Api.ObserveAsync([new { topic = "crashes" }], Receive, token), token);
        }

        public void Network()
        {
            var controls = Slot();
            var events = new ObservableCollection<string>();
            var list = EventList(T("inspector.network"), events);
            form.Children.Add(list);
            FitList(list);
            string current = "";
            Watch("networkTraffic", state =>
            {
                var lifecycle = state.Str("lifecycle");
                var trafficId = state.Str("trafficId");
                var label = lifecycle switch
                {
                    "off" => "tools.off",
                    "starting" => "tools.starting",
                    "intercepting" => "tools.intercepting",
                    "reattach-required" => "tools.reattach",
                    "stopping" => "tools.stopping",
                    "failed" => "tools.failed",
                    _ => "tools.unknown"
                };
                if (lifecycle == "off")
                {
                    current = "";
                    detailLife?.Cancel();
                    events.Clear();
                    if (applicationId == "")
                        Section(controls, T("inspector.network"), Row(T(label), ActionButton("application.context.picker", shell.PickApp)));
                    else
                    {
                        var start = Send("tools.start", "network-traffic", () => new { deviceId, applicationId });
                        Section(controls, appName, ToolNote(T("tools.network_note")).MarginOf(12, 9, 12, 9), Row(T(label), start));
                    }
                    return;
                }
                var stop = Send("tools.stop", "network-traffic-stops", () => new { deviceId });
                stop.IsEnabled = CanChange && lifecycle is not ("starting" or "stopping");
                var rows = new List<UIElement>
                {
                    Row(T(label), stop),
                    Value(T("tools.connections"), Display(state, "openConnectionCount"))
                };
                if (state.Flag("requiresRelaunch")) rows.Add(ToolNote(T("tools.reopen")).MarginOf(12, 8, 12, 8));
                Section(controls, state.Str("applicationId"), rows.ToArray());
                if (trafficId == current) return;
                current = trafficId;
                var ct = DetailToken();
                events.Clear();
                if (trafficId.Length == 0) return;
                var open = new
                {
                    type = "network.events.open", requestId = Guid.NewGuid().ToString(), deviceId, trafficId,
                    clientKind = "desktop", clientInstanceId = target.Api.InstanceId
                };
                Follow("network-events", open, message =>
                {
                    var item = message.Field("event");
                    if (item.ValueKind != JsonValueKind.Object) return;
                    var method = item.Str("method");
                    var statusCode = Display(item, "status");
                    var url = item.Str("url");
                    if (Uri.TryCreate(url, UriKind.Absolute, out var address))
                        url = address.Host + address.AbsolutePath;
                    if (method.Length == 0 && statusCode.Length == 0) return;
                    Append(events, item.Str("flowId") + "  " + method + statusCode + "   " + url);
                }, ct);
            });
        }

        void FitList(ListBox list)
        {
            void Resize()
            {
                if (list.IsLoaded && View.IsAncestorOf(list))
                    list.Height = Math.Max(130, View.ActualHeight - list.TranslatePoint(new Point(), View).Y - 16);
            }
            list.Loaded += (_, _) => Resize();
            View.SizeChanged += (_, _) => Resize();
        }

        public void Performance()
        {
            var panel = Slot();
            var history = new Queue<double>();
            Watch("performance", data =>
            {
                var metrics = data.Field("metrics");
                var rows = new List<UIElement>();
                void Metric(JsonElement parent, string key, string label, string format = "N0", double divisor = 1)
                {
                    var metric = parent.Field(key);
                    if (metric.ValueKind != JsonValueKind.Number) return;
                    var amount = metric.GetDouble() / divisor;
                    rows.Add(Value(T(label), amount.ToString(format, CultureInfo.CurrentCulture)));
                }
                if (metrics.Field("cpuPercent") is { ValueKind: JsonValueKind.Number } cpu)
                {
                    var percent = cpu.GetDouble();
                    if (history.Count == 30) history.Dequeue();
                    history.Enqueue(percent);
                    var peak = Math.Max(100, history.Max());
                    var graph = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 30, Height = 104 };
                    Name(graph, T("tools.cpu"));
                    foreach (var sample in history)
                    {
                        var bar = Box(null, Accent, 2).Size(6, sample / peak * graph.Height).Place(H.Center, V.Bottom);
                        bar.ToolTip = sample.ToString("N1") + "%";
                        graph.Children.Add(bar);
                    }
                    rows.Add(graph.MarginOf(14, 12, 14, 12));
                }
                Metric(metrics, "cpuPercent", "tools.cpu", "N1");
                Metric(metrics, "residentMemoryBytes", "tools.resident", "N1", 1048576);
                Metric(metrics.Field("process"), "threadCount", "tools.threads");
                Metric(metrics.Field("frames"), "jankPercent", "tools.jank", "N1");
                Metric(metrics.Field("frames"), "droppedFrameCount", "tools.frames");
                Metric(metrics.Field("frames"), "p95Milliseconds", "tools.frame_time", "N2");
                Metric(metrics.Field("network"), "receivedBytesPerSecond", "tools.incoming");
                Metric(metrics.Field("network"), "sentBytesPerSecond", "tools.outgoing");
                Section(panel, data.Str("applicationId") is { Length: > 0 } name ? name : T("inspector.performance"), rows.ToArray());
            }, applicationId == "" ? null : new { applicationId });
        }
    }
}
