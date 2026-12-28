using System.Windows.Media.Imaging;

namespace TrailDesktop;

sealed class Device(TrailClient api, JsonElement data, CancellationToken lifetime) : IDisposable
{
    readonly CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
    public CancellationToken Token => source.Token;
    public TrailClient Api { get; } = api;
    public JsonElement Data { get; set; } = data;
    public string Id => Data.Str("deviceId");
    public string Name => Data.Str("name");
    public string OS => Data.Str("runtime");
    public string Reference => Data.Str("reference");
    public string Serial => Id[(Id.IndexOf(':') + 1)..];
    public string Model => Data.Str("modelName") is { Length: > 0 } name ? name : Data.Str("hardwareModel");
    public bool Android => Data.Str("platform") == "android";
    public bool Physical => Data.Str("environment") == "physical";
    public string Glyph => Android ? "android-phone" : Model.StartsWith("iPad", StringComparison.Ordinal) ? "tablet" : "iphone";
    public string Link => Data.Field("physicalConnection").Str("activeTransport") switch
    {
        "wifi" => "wifi", "usb" => "usb", _ => ""
    };
    public string State => Data.Str("displayState");
    public bool Available => State is "on" or "inUse" or "off" or "connected";
    public bool On => State is "on" or "inUse";
    public bool Eligible => Available && On && Data.Field("holder").ValueKind is (JsonValueKind.Undefined or JsonValueKind.Null) &&
        (!Physical || State == "inUse" && Data.Field("usage").Flag("requested"));

    public int InspectorGroup;
    public int[] InspectorTabs = new int[4];
    public string? AppId, AppName;
    public BitmapSource? AppIcon;
    public CancellationTokenSource? IconLife;
    public string Presence = "";
    public bool ExplicitApp;
    public readonly Dictionary<string, string> Titles = new();
    public JsonElement Controller;
    public bool Agent => Controller.Field("client").ValueKind == JsonValueKind.Object &&
        Controller.Field("client").Str("instanceId") != Api.InstanceId;
    public void Dispose()
    {
        source.Cancel();
        source.Dispose();
    }
}

sealed partial class Shell
{
    readonly CancellationTokenSource lifetime = new();
    CancellationToken Lifetime => lifetime.Token;
    TrailClient? client;
    bool CanUse => device is { Eligible: true, Agent: false } && streamReady && !Running;
    bool connecting;
    Exception? connectionFailure;
    string? connectionIssue => connectionFailure == null ? null : ErrorText(connectionFailure, true);
    CancellationTokenSource? selection;
    CancellationTokenSource? connection;
    readonly Grid workbench;
    Window? detached;


    async void Connect()
    {
        if (connecting || client != null || lifetime.IsCancellationRequested) return;
        connecting = true;
        connectionFailure = null;
        Mirror();
        var retries = new[] { 0, 150, 450, 1200, 2400 };
        foreach (var delay in retries)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
            connection = attempt;
            try
            {
                if (delay > 0) await Task.Delay(delay, attempt.Token);
                client = await TrailClient.StartAsync(attempt.Token);
                var started = false;
                await client.ObserveAsync([new { topic = "devices" }], update =>
                {
                    var value = update.Field("value");
                    if (value.ValueKind == JsonValueKind.Undefined) return;
                    if (!started)
                    {
                        started = true;
                        connecting = false;
                        connectionFailure = null;
                        StartActivity();
                        if (settingsTab.HasValue) SettingsPage(settingsTab.Value);
                    }
                    UpdateDevices(value);
                }, attempt.Token);
            }
            catch (OperationCanceledException) when (attempt.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
                connecting = true;
                connectionFailure = ex is TrailException ? ex : new TrailException("daemon_unavailable");
                if (ex is TrailException { Code: "protocol_mismatch" or "missing_cli" or "invalid_registry" }) break;
            }
            finally
            {
                Disconnect();
            }
        }
        connecting = false;
        Mirror();
        if (settingsTab.HasValue) SettingsPage(settingsTab.Value);
    }

    void Shutdown()
    {
        SavePreferences();
        lifetime.Cancel();
        Disconnect();
        notification.Stop();
        detached?.Close();
    }

    void Disconnect()
    {
        // Cancel subscriptions and in-flight requests before disposing the endpoint or admitting its replacement.
        connection?.Cancel();
        connection = null;
        CloseActivity();
        EndSelection();
        foreach (var d in devices) d.Dispose();
        devices.Clear();
        device = null;
        client?.Dispose();
        client = null;
        if (!lifetime.IsCancellationRequested)
        {
            Refresh();
            if (settingsTab.HasValue) SettingsPage(settingsTab.Value);
        }
    }

    void UpdateDevices(JsonElement value)
    {
        var old = device;
        var eligible = old?.Eligible;
        var state = old?.State;
        var boot = old?.Data.Str("bootIdentity");
        var remaining = devices.ToDictionary(d => d.Id);
        devices.Clear();
        foreach (var descriptor in value.Items("devices"))
        {
            if (!remaining.Remove(descriptor.Str("deviceId"), out var next))
                next = new Device(client!, descriptor, connection!.Token);
            next.Data = descriptor;
            devices.Add(next);
        }


        if (old == null || !devices.Contains(old))
        {
            // Discovery alone never opens a session or acquires a device lease.
            var idle = devices.FirstOrDefault(d => !d.Physical && d.State == "off");
            if (old != null || idle != null) Select(idle, true);
            else { Devices(Compact && !drawerNav); Mirror(); }
        }
        else if (eligible != old.Eligible || Rebooted(boot, old.Data.Str("bootIdentity")))
        {
            Select(old, true);
        }
        else
        {
            Devices(Compact && !drawerNav);
            if (old.State != state && !old.Eligible) Mirror();
        }
        foreach (var removed in remaining.Values) removed.Dispose();
        SyncActivity();
    }

    static bool Rebooted(string? before, string after) =>
        !string.IsNullOrEmpty(before) && after.Length > 0 && before != after;

    void RefreshInspector()
    {
        if (device is null || !device.Eligible || !streamReady)
        {
            CloseInspector();
            inspector.Children.Clear();
            return;
        }
        Inspector();
    }

    void EndSelection()
    {
        CloseInspector();
        StopStream();
        CancelAppIcon();
        heldTurns = null;
        requestedTurns = null;
        selection?.Cancel();
        selection?.Dispose();
        selection = null;
    }

    void Select(Device? d, bool force = false)
    {
        if (!force && inLibrary) CloseGallery(false);
        if (!force || drawerNav || drawerTools != null) Dismiss();
        if (d != device || force)
        {
            EndSelection();
            if (detached != null)
            {
                var existing = detached;
                detached = null;
                existing.Content = null;
                existing.Close();
            }
            device = d;
            if (d?.Eligible == true)
            {
                selection = CancellationTokenSource.CreateLinkedTokenSource(d.Token);
                _ = WatchSelectionAsync(d, selection.Token);
                _ = WatchCatalogAsync(d, selection.Token);
                _ = WatchOrientationAsync(d, selection.Token);
                if (d.AppId is { } id) LoadAppIcon(d, id, selection.Token);
            }
        }
        Refresh();
    }

    async Task WatchSelectionAsync(Device d, CancellationToken ct)
    {
        try
        {
            await d.Api.ObserveAsync([
                new { topic = "deviceDrivers", deviceId = d.Id },
                new { topic = "applicationContext", deviceId = d.Id }
            ], change =>
            {
                var value = change.Field("value");
                if (value.ValueKind != JsonValueKind.Object || device != d || ct.IsCancellationRequested) return;
                if (value.Str("state") == "unavailable")
                {
                    if (change.Str("id") == "0")
                    {
                        StopStream();
                        streamIssue = ErrorText(value.Failure());
                        Mirror();
                        RefreshInspector();
                    }
                    return;
                }
                if (value.Flag("available") || value.Str("state") == "available") value = value.Field("data");
                if (change.Str("id") == "0")
                {
                    bool wasAgent = d.Agent;
                    string driver = d.Controller.Field("client").Str("instanceId");
                    d.Controller = value.Field("controller");
                    if (stream != null && wasAgent == d.Agent &&
                        driver == d.Controller.Field("client").Str("instanceId")) return;
                    if (d.Agent) EndGesture("cancelled");
                    if (stream == null) StartStream(d, ct);
                    Mirror();
                    RefreshInspector();
                }
                else
                {
                    var selected = value.Str("selectedApplicationId");
                    var foreground = value.Str("surfaceApplicationId");
                    var id = selected.Length > 0 ? selected : foreground;
                    d.ExplicitApp = selected.Length > 0;
                    var presence = value.Field("applicationPresence").Str("presence");
                    var changed = presence != d.Presence;
                    d.Presence = presence;
                    if (id == (d.AppId ?? ""))
                    {
                        if (changed) Mirror();
                    }
                    else SelectApp(id, d.Titles.GetValueOrDefault(id, id));
                }
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            StopStream();
            streamIssue = ErrorText(ex);
            Mirror();
        }
    }

    void SelectApp(string id, string name)
    {
        if (device == null || ((device.AppId ?? "") == id && (device.AppName ?? "") == name)) return;
        bool iconChanged = device.AppId != id;
        if (iconChanged) CancelAppIcon();
        if (id.Length > 0 && name.Length > 0) device.Titles[id] = name;
        device.AppId = id.Length == 0 ? null : id;
        device.AppName = id.Length == 0 ? null : name;
        if (iconChanged && device.AppId != null && selection != null) LoadAppIcon(device, id, selection.Token);
        Mirror();
        RefreshInspector();
    }

    ContextMenu DeviceMenu(Device target)
    {
        var items = new List<Control>();
        if (!target.Physical && target.Available && !target.Agent && target.State is "on" or "off" && !(target == device && Running))
        {
            if (target.On)
                items.Add(Option(T("command.restart_device"), "restart",
                    () => Execute(target, "/v0/device-restarts", new { deviceId = target.Id })));
            items.Add(Option(T(target.On ? "command.shutdown_device" : "device.start.action"), "power",
                () => Execute(target, target.On ? "/v0/device-stops" : "/v0/device-starts", new { deviceId = target.Id })));
        }
        items.Add(Option(T("device.copy_serial"), "copy", () => Copy(target.Serial)));
        return MenuOf(items.ToArray());
    }

    Task<JsonElement> PowerAsync(Device d, bool on) =>
        d.Api.PostAsync(on ? "/v0/device-starts" : "/v0/device-stops", new { deviceId = d.Id }, d.Token);

    async void Execute(Device d, string path, object body)
    {
        if (!devices.Contains(d)) return;
        var ct = d.Token;
        try { await d.Api.PostAsync(path, body, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Notify(ErrorText(ex)); }
    }

    static string ErrorText(Exception error, bool connecting = false) => T(error switch
    {
        TrailException { Code: "protocol_mismatch" } => "connection.version",
        TrailException { Code: "missing_cli" } => "connection.install",
        TrailException { Code: "unauthorized" or "invalid_registry" or "authentication_failed" } => "connection.identity",
        TrailException { Code: "device_not_found" or "device_unavailable" } => "offline",
        TrailException { Code: "device_in_use" or "control_held" } => "device.busy",
        TrailException { Code: "capability_unavailable" or "capability_missing" or "unsupported" or "not_supported" } => "unsupported",
        TrailException { Code: "permission_denied" } => "request.denied",
        OperationCanceledException => "request.timeout",
        _ when connecting => "connection.failed",
        _ => "request.failed"
    });
}
