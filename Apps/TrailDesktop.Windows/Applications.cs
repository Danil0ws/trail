using System.Net.Http;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace TrailDesktop;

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
                if (state.Str("state") == "unavailable") return;
                var apps = state.Str("state") == "available" ? state.Field("data") : state;
                if (apps.Field("applications").ValueKind != JsonValueKind.Array) return;
                d.Titles.Clear();
                foreach (var installed in apps.Items("applications"))
                    d.Titles[installed.Str("applicationId")] = installed.Str("name");
                if (d.AppId != null && d.Titles.TryGetValue(d.AppId, out var name) && name != d.AppName)
                {
                    d.AppName = name;
                    Mirror();
                }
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
