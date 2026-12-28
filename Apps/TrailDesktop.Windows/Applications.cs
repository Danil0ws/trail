using System.Net.Http;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace TrailDesktop;

internal readonly record struct AppOffer(string LabelKey, string Operation, string TargetId, string? HintName = null);

internal readonly record struct AppBar(string? DisplayId, string? Title, string? SelectedId,
    string? Presence, AppOffer? Offer);

// An observation can name the app above the mirror. Only a selection from
// the daemon makes it the target of lifecycle actions.
internal sealed class AppContextState
{
    readonly Dictionary<string, (string Name, bool System)> inventory = new();
    string? selected, observed, hint, presence;
    public AppBar Bar { get; private set; }

    public bool ApplyContext(JsonElement snapshot)
    {
        var state = snapshot.Field("applicationPresence");
        selected = snapshot.Str("selectedApplicationId") is { Length: > 0 } id ? id : null;
        observed = state.Str("observedApplicationId") is { Length: > 0 } app ? app :
            snapshot.Str("surfaceApplicationId") is { Length: > 0 } surface ? surface : null;
        var suggestion = state.Field("hint").Str("applicationId");
        hint = suggestion.Length > 0 && suggestion != selected ? suggestion : null;
        presence = selected == null ? null : state.Str("presence");
        if (presence == "") presence = "unknown";
        return Update();
    }

    public bool UpdateInventory(JsonElement data)
    {
        inventory.Clear();
        foreach (var app in data.Items("applications"))
            inventory[app.Str("applicationId")] = (app.Str("name"), app.Flag("system"));
        return Update();
    }

    bool Update()
    {
        var id = selected ?? observed;
        var name = id != null && inventory.TryGetValue(id, out var app) ? app.Name : id;
        var next = new AppBar(id, name, selected, presence, Offer());
        if (next == Bar) return false;
        Bar = next;
        return true;
    }

    AppOffer? Offer()
    {
        if (selected == null) return null;
        if (hint != null && inventory.TryGetValue(hint, out var app) && !app.System)
            return new("app_pill.hint %@", "select", hint, app.Name);

        return presence switch
        {
            "background" => new("application.presence.background", "activate", selected),
            "not-running" => new("application.presence.not_running", "launch", selected),
            "unknown" when hint != null => new("application.presence.background", "launch", selected),
            _ => null
        };
    }
}

sealed partial class Shell
{
    async Task WatchCatalogAsync(Device d, CancellationToken ct)
    {
        try
        {
            await d.Api.ObserveAsync([new { topic = "applications", deviceId = d.Id }], change =>
            {
                if (ct.IsCancellationRequested || device != d) return;
                var state = change.Field("value");
                var apps = state.Str("state") == "available" ? state.Field("data") : state;
                if (d.Applications.UpdateInventory(apps)) Mirror();
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
    }

    void CancelAppIcon()
    {
        if (device == null) return;
        device.IconLife?.Cancel();
        device.IconLife?.Dispose();
        device.IconLife = null;
        device.AppIcon = null;
    }

    async void LoadAppIcon(Device d, string id, CancellationToken lifetimeToken)
    {
        CancelAppIcon();
        d.IconLife = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        var ct = d.IconLife.Token;
        try
        {
            var info = await d.Api.PostAsync("/v0/application-icons", new { deviceId = d.Id, applicationId = id }, ct);
            if (ct.IsCancellationRequested || !info.Flag("assetAvailable") || info.Str("applicationId") != id) return;
            var bytes = await d.Api.IconAsync(d.Id, id, info.Str("revision"), info.Str("sha256"), ct);
            if (ct.IsCancellationRequested || d.AppId != id || device != d) return;
            using var input = new MemoryStream(bytes, false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 64;
            image.StreamSource = input;
            image.EndInit();
            image.Freeze();
            d.AppIcon = image;
            Mirror();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
    }
}

sealed partial class TrailClient
{
    public async Task<byte[]> IconAsync(string deviceId, string applicationId, string revision, string sha256, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v0/application-icon-assets")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                deviceId, applicationId, revision, sha256, clientKind = "desktop", clientInstanceId = InstanceId
            })
        };
        using var response = await http.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new TrailException("icon_unavailable");
        if (response.Content.Headers.ContentLength is not long size || size is < 1 or > 4194304 ||
            response.Content.Headers.ContentType?.MediaType is not ("image/png" or "image/jpeg"))
            throw new InvalidDataException();
        var bytes = new byte[size];
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        await stream.ReadExactlyAsync(bytes, ct);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        return bytes;
    }
}
