using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace TrailDesktop;

sealed partial class Shell
{
    readonly Grid library = new() { Visibility = Visibility.Collapsed };
    bool inLibrary, galleryVideos, galleryInfo = true, quickLook, framed = true, touches = true;
    string? chosenCapture, appFilter, deviceFilter;
    Window? galleryWindow;
    readonly TextBlock galleryStatus = Txt("", 13, true);
    readonly DispatcherTimer galleryNotification = new() { Interval = TimeSpan.FromSeconds(2.4) };
    MediaElement? player;
    SilentPlayback? silent;
    Slider? playbackSlider;
    bool updatingPosition;
    readonly DispatcherTimer playbackClock = new() { Interval = TimeSpan.FromMilliseconds(200) };
    bool paused;
    string? playingId;
    readonly HashSet<string> exporting = [];

    void GalleryNotice(string message)
    {
        if (galleryWindow == null) { Notify(message); return; }
        galleryStatus.Text = message;
        galleryStatus.Visibility = Visibility.Visible;
        galleryNotification.Stop();
        galleryNotification.Start();
    }

    void ShowCaptures()
    {
        Dismiss();
        if (galleryWindow != null)
        {
            galleryWindow.Activate();
            return;
        }
        inLibrary = true;
        workbench.Visibility = Visibility.Hidden;
        library.Visibility = Visibility.Visible;
        Navigation();
        DrawGallery();
    }

    void CloseGallery(bool refresh = true)
    {
        if (!inLibrary) return;
        if (galleryWindow == null) StopPlayback();
        inLibrary = false;
        quickLook = false;
        workbench.Visibility = Visibility.Visible;
        library.Visibility = Visibility.Collapsed;
        library.Children.Clear();
        if (refresh) Refresh();
    }

    void GalleryWindow()
    {
        Dismiss();
        CloseGallery();
        if (galleryWindow == null)
        {
            var panel = ActivityWindow(T("captures.title"), 1090, 746);
            galleryWindow = panel;
            galleryStatus.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(galleryStatus, AutomationLiveSetting.Polite);
            var host = new DockPanel();
            DockPanel.SetDock(galleryStatus, Dock.Bottom);
            host.Children.Add(galleryStatus.MarginOf(16, 6, 16, 8));
            panel.Content = host;
            void HideStatus(object? sender, EventArgs e)
            {
                galleryNotification.Stop();
                galleryStatus.Visibility = Visibility.Collapsed;
            }
            galleryNotification.Tick += HideStatus;
            panel.Closed += (_, _) =>
            {
                galleryNotification.Stop();
                galleryNotification.Tick -= HideStatus;
                host.Children.Clear();
                galleryWindow = null;
                StopPlayback();
                DrawGallery();
            };
            panel.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && !quickLook) panel.Close();
                else GalleryKeys(e);
            };
            DrawGallery();
            panel.Show();
        }
        galleryWindow.Activate();
    }

    bool GalleryKeys(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (quickLook) SelectCapture(chosenCapture);
            else CloseGallery();
        }
        else if (e.Key == Key.Space && chosenCapture != null && Keyboard.FocusedElement is not Button)
            SelectCapture(chosenCapture, !quickLook);
        else if (e.Key == Key.I && Keyboard.Modifiers == ModifierKeys.Control)
        {
            galleryInfo = !galleryInfo;
            SelectCapture(chosenCapture);
        }
        else return false;
        e.Handled = true;
        return true;
    }

    void SelectCapture(string? id, bool large = false)
    {
        chosenCapture = id;
        quickLook = large;
        StopPlayback();
        DrawGallery();
    }

    void DrawGallery()
    {
        if (!inLibrary && galleryWindow == null) return;
        var rows = captures.Where(c => c.Str("kind") == (galleryVideos ? "video" : "image")
            && (appFilter == null || c.Str("applicationId") == appFilter)
            && (deviceFilter == null || c.Str("deviceId") == deviceFilter)).ToArray();
        if (chosenCapture == null || !rows.Any(c => c.Str("captureId") == chosenCapture))
        {
            StopPlayback();
            chosenCapture = rows.FirstOrDefault().Str("captureId");
            quickLook = false;
        }
        if (inLibrary)
        {
            library.Children.Clear();
            library.Children.Add(GalleryView(rows, false));
        }
        if (galleryWindow?.Content is DockPanel host)
        {
            if (host.Children.Count > 1) host.Children.RemoveAt(1);
            host.Children.Add(GalleryView(rows, true));
        }
    }

    ContextMenu CaptureFilters()
    {
        MenuItem Group(string key, string all, string field, string title, string? selected, Action<string?> apply)
        {
            var group = new MenuItem { Header = T(key) };
            group.Items.Add(Option(T(all), null, () => apply(null), selected == null));
            foreach (var row in captures.Where(c => c.Str(field).Length > 0).DistinctBy(c => c.Str(field)))
            {
                var id = row.Str(field);
                var label = row.Str(title);
                group.Items.Add(Option(label.Length > 0 ? label : id, null, () => apply(id), id == selected));
            }
            return group;
        }
        return MenuOf(Group("captures.filter.app", "captures.filter.all_apps", "applicationId", "applicationName",
                appFilter, value => { appFilter = value; SelectCapture(null); }),
            Group("captures.filter.device", "captures.filter.all_devices", "deviceId", "deviceName",
                deviceFilter, value => { deviceFilter = value; SelectCapture(null); }),
            new Separator(), Option(T("captures.clear_filters"), "filter", ClearCaptureFilters));
    }

    void ClearCaptureFilters()
    {
        appFilter = deviceFilter = null;
        SelectCapture(null);
    }

    FrameworkElement GalleryView(JsonElement[] rows, bool ownWindow)
    {
        var title = Txt(T("captures.title"), 20, true).MarginOf(17, 0, 16);
        var kinds = Line().Place(H.Left);
        foreach (bool video in new[] { false, true })
        {
            string label = T(video ? "captures.kind.videos" : "captures.kind.images");
            var tab = Btn(label, () => { galleryVideos = video; SelectCapture(null); }, label);
            var slot = Layers(tab);
            slot.Height = 48;
            if (video == galleryVideos)
            {
                var marker = Pill().MarginOf(0, 0, 0, 3);
                marker.IsHitTestVisible = false;
                slot.Children.Add(marker);
            }
            kinds.Children.Add(slot);
        }
        bool filtered = appFilter != null || deviceFilter != null;
        var filter = Tool("filter", T("captures.filter"), () => { });
        filter.Click += (_, _) => Drop(filter, CaptureFilters());
        if (filtered) filter.Fill(Hover);
        var info = Tool("info", T("captures.info"), () => { galleryInfo = !galleryInfo; SelectCapture(chosenCapture); });
        if (galleryInfo && !quickLook) info.Fill(Hover);
        var tools = Line(filter, info);
        if (!ownWindow) tools.Children.Add(Tool("new-window", T("sidebar.gallery.open_in_new_window"), GalleryWindow));
        if (quickLook) tools.Children.Add(Tool("exit-full-screen", T("action.close"), () => SelectCapture(chosenCapture)));
        else if (!ownWindow) tools.Children.Add(Tool("close", T("action.close"), () => CloseGallery()));
        var header = Pair(Line(title, kinds), tools.MarginOf(0, 0, 8));
        header.Height = 48;
        var layout = new Grid();
        if (!libraryReady || libraryError != null)
        {
            var message = Txt(libraryError ?? T(activity == null ? "activity.disconnected" : "gallery.loading"));
            layout.Children.Add(message.Place(H.Center));
        }
        else if (rows.Length == 0)
        {
            string key = filtered ? "captures.filter_empty" : galleryVideos ? "captures.videos_empty" : "captures.images_empty";
            var empty = Stack(Icon(galleryVideos ? "video" : "captures", 42, Muted).Place(H.Center),
                Txt(T(key), 18, true).Place(H.Center).MarginOf(0, 12)).Place(H.Center);
            if (filtered)
                empty.Children.Add(ActionButton("captures.clear_filters", ClearCaptureFilters).Place(H.Center).MarginOf(0, 12));
            else empty.Children.Add(Txt(T(galleryVideos ? "empty.video" : "empty.image"), 14, false, Muted).Place(H.Center).MarginOf(0, 8));
            layout.Children.Add(empty);
        }
        else
        {
            var grid = Stack().MarginOf(16, 0, 14, 20);
            foreach (var day in rows.GroupBy(item => CaptureDate(item)?.Date))
            {
                var heading = day.Key == DateTime.Today ? T("captures.today") :
                    day.Key == DateTime.Today.AddDays(-1) ? T("captures.yesterday") : day.Key?.ToShortDateString();
                if (heading != null) grid.Children.Add(Txt(heading, 16, true).MarginOf(5, 16, 0, 9));
                var tiles = new WrapPanel();
                foreach (var item in day) tiles.Children.Add(CaptureTile(item, layout));
                grid.Children.Add(tiles);
            }
            var list = Scroll(grid);
            var details = CaptureDetails(rows.First(c => c.Str("captureId") == chosenCapture), ownWindow);
            var divider = Rule(true);
            var host = Layers(list, divider, details);
            host.ColumnDefinitions.Add(new());
            host.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            host.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(divider, 1);
            Grid.SetColumn(details, 2);
            host.SizeChanged += (_, e) =>
            {
                double width = e.NewSize.Width;
                bool side = galleryInfo && width >= 682;
                host.ColumnDefinitions[0].Width = new GridLength(quickLook ? 0 : 1, GridUnitType.Star);
                host.ColumnDefinitions[2].Width = quickLook ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
                list.Visibility = quickLook ? Visibility.Collapsed : Visibility.Visible;
                divider.Visibility = !quickLook && side ? Visibility.Visible : Visibility.Collapsed;
                details.Visibility = quickLook || side ? Visibility.Visible : Visibility.Collapsed;
                details.Width = quickLook ? double.NaN : Math.Clamp(width * .345, 304, 385);
                title.Visibility = width < 460 ? Visibility.Collapsed : Visibility.Visible;
            };
            layout.Children.Add(host);
        }
        return Above(Stack(header, Rule()), layout).Fill(Layer);
    }

    static readonly DateTimeOffset CaptureEpoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    internal static DateTime? CaptureDate(JsonElement item)
    {
        var date = item.Field("createdAt");
        if (date.ValueKind == JsonValueKind.String && date.TryGetDateTimeOffset(out var timestamp))
            return timestamp.LocalDateTime;
        // Gallery snapshots also carry Foundation dates in seconds since 2001 UTC.
        if (date.ValueKind == JsonValueKind.Number && date.TryGetDouble(out var seconds) &&
            seconds >= (DateTimeOffset.MinValue - CaptureEpoch).TotalSeconds &&
            seconds < (DateTimeOffset.MaxValue - CaptureEpoch).TotalSeconds)
            return CaptureEpoch.AddSeconds(seconds).LocalDateTime;
        return null;
    }

    internal static TimeSpan? CaptureDuration(JsonElement item)
    {
        var duration = item.Field("video").Field("durationMilliseconds");
        if (duration.ValueKind == JsonValueKind.Number && duration.TryGetDouble(out var ms) &&
            ms >= 0 && ms < TimeSpan.MaxValue.TotalMilliseconds)
            return TimeSpan.FromMilliseconds(ms);
        return null;
    }

    static string CaptureApp(JsonElement item) => item.Str("applicationName") is { Length: > 0 } name ? name :
        item.Str("applicationId") is { Length: > 0 } app ? app : item.Str("name");

    static BitmapImage LoadCaptureImage(string file, int width = 0)
    {
        using var data = File.OpenRead(file);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = data;
        image.DecodePixelWidth = width;
        image.EndInit();
        image.Freeze();
        return image;
    }

    static FrameworkElement CapturePicture(JsonElement item, bool tile = false)
    {
        bool video = item.Str("kind") == "video";
        string file = tile ? item.Str("thumbnail") : item.Str("preview");
        if (file.Length == 0 && !video) file = item.Field("image").Str("file");
        if (file.Length == 0) file = item.Str("thumbnail");
        var image = new Image { Stretch = Stretch.Uniform };
        var canvas = Layers(Icon(video ? "video" : "image", 38, Muted).Place(H.Center), image);
        if (file.Length == 0) return canvas;
        string folder = item.Str("path");
        if (!Path.IsPathFullyQualified(folder) || Path.IsPathRooted(file) || file.Split('/', '\\').Contains("..")) return canvas;
        image.Loaded += async (_, _) =>
        {
            if (image.Source != null) return;
            try
            {
                var source = await Task.Run(() => LoadCaptureImage(Path.Combine(folder, file), tile ? 240 : 0));
                if (!image.IsLoaded) return;
                image.Source = source;
                canvas.Children[0].Visibility = Visibility.Collapsed;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                NotSupportedException or ArgumentException or FormatException or COMException)
            {
                System.Diagnostics.Debug.WriteLine("Capture preview unavailable: " + error.GetType().Name);
            }
        };
        return canvas;
    }

    FrameworkElement CaptureTile(JsonElement item, FrameworkElement host)
    {
        string id = item.Str("captureId");
        var tile = Box(CapturePicture(item, true).MarginOf(8, 8, 8, 8), CardFill, 6, Edge).Size(147, 166);
        if (id == chosenCapture)
        {
            tile.SetResourceReference(Border.BorderBrushProperty, Accent);
            tile.BorderThickness = new Thickness(2);
        }
        var title = Txt(CaptureApp(item), 13, true);
        title.MaxWidth = 143;
        string description = item.Str("deviceName");
        if (CaptureDate(item) is DateTime taken) description += " · " + taken.ToShortTimeString();
        var detail = Txt(description, 12, false, Muted);
        detail.MaxWidth = 146;
        var face = Layers(tile);
        if (item.Str("kind") == "video")
        {
            var glyph = item.Str("phase") == "recording" ? "record" : "play";
            face.Children.Add(Box(Icon(glyph, 13).MarginOf(6, 5, 6, 5), "ControlSolidFillColorDefaultBrush", 4, Edge)
                .Place(H.Left, V.Bottom).MarginOf(8, 0, 0, 8));
        }
        var button = Btn(Stack(face, title.MarginOf(2, 5), detail.MarginOf(2, 2)),
            () => SelectCapture(id, host.ActualWidth < 682 || id == chosenCapture), item.Str("name"));
        button.Padding = new Thickness(4, 4, 4, 8);
        button.ContextMenu = MenuOf(Option(T("captures.quick_look"), "full-screen", () => SelectCapture(id, true)),
            Option(T("captures.save"), "save", () => _ = ExportAsync(item, GalleryAction.Save)),
            Option(T("captures.delete"), "trash", () => RemoveCapture(item)));
        if (item.Str("phase") == "recording")
            button.ContextMenu = MenuOf(Option(T("command.stop_recording"), "stop", () => _ = EndRecordingAsync(id)));
        return button;
    }

    FrameworkElement CaptureDetails(JsonElement item, bool ownWindow)
    {
        string id = item.Str("captureId");
        bool video = item.Str("kind") == "video";
        bool recording = item.Str("phase") == "recording";
        var actions = Line(Tool(quickLook ? "exit-full-screen" : "full-screen", T("captures.quick_look"),
            () => SelectCapture(id, !quickLook)));
        if (recording)
            actions.Children.Add(Tool("stop", T("command.stop_recording"), () => _ = EndRecordingAsync(id)));
        else
        {
            if (!video) actions.Children.Add(Tool("copy", T("captures.copy"), () => _ = ExportAsync(item, GalleryAction.Copy)));
            actions.Children.Add(Tool("save", T("captures.save"), () => _ = ExportAsync(item, GalleryAction.Save)));
            actions.Children.Add(Tool("trash", T("captures.delete"), () => RemoveCapture(item)));
        }
        var bar = Pair(Txt(item.Str("name"), 15, true), actions).MarginOf(16, 5, 9, 4);
        var footer = Stack().MarginOf(16, 0, 16, 14);
        FrameworkElement picture = CapturePicture(item);
        if (video && !recording)
        {
            if ((player != null || silent != null) && playingId == id && ownWindow == (galleryWindow != null))
            {
                picture = (FrameworkElement?)player ?? silent!.Picture;
                if (picture.Parent is Panel old) old.Children.Remove(picture);
                var seek = new Slider { Minimum = 0, VerticalAlignment = V.Center };
                if (player?.NaturalDuration.HasTimeSpan == true) seek.Maximum = player.NaturalDuration.TimeSpan.TotalMilliseconds;
                else if (CaptureDuration(item) is TimeSpan length)
                    seek.Maximum = length.TotalMilliseconds;
                seek.Value = PlaybackPosition.TotalMilliseconds;
                playbackSlider = seek;
                Name(seek, T("captures.info.duration"));
                seek.ValueChanged += (_, _) =>
                {
                    if (updatingPosition || seek != playbackSlider) return;
                    var position = TimeSpan.FromMilliseconds(seek.Value);
                    if (player != null) player.Position = position;
                    else silent?.Seek(position, paused);
                };
                footer.Children.Add(Pair(seek, Tool(paused ? "play" : "pause", T(paused ? "captures.play" : "captures.pause"), () =>
                {
                    paused = !paused;
                    if (silent != null) silent.SetPaused(paused);
                    else if (paused) player?.Pause();
                    else player?.Play();
                    DrawGallery();
                })));
            }
            else
            {
                var play = Btn(Icon("play", 24), () => _ = ExportAsync(item, GalleryAction.Play), T("captures.play"), false);
                play.IsEnabled = !exporting.Contains(id);
                picture = Layers(picture, play.Place(H.Center));
            }
        }
        if (item.Str("phase") == "interrupted") footer.Children.Add(Txt(T("gallery.interrupted"), 13, false, Critical));
        if (!quickLook && !recording)
        {
            var frame = Switch(T("captures.device_frame"), framed, value => framed = value);
            footer.Children.Add(Pair(Txt(T("captures.device_frame")), frame).MarginOf(0, 5));
            if (video) footer.Children.Add(Pair(Txt(T("captures.touches")),
                Switch(T("captures.touches"), touches, value => touches = value)).MarginOf(0, 6));
            var info = Stack();
            void Fact(string key, string text)
            {
                if (text.Length > 0) info.Children.Add(Pair(Txt(T(key), 13, false, Muted), Txt(text, 13)).MarginOf(10, 6, 10, 6));
            }
            Fact("captures.info.device", item.Str("deviceName"));
            Fact("captures.info.app", CaptureApp(item));
            if (CaptureDate(item) is DateTime taken) Fact("captures.info.date", taken.ToString("g"));
            var image = item.Field("image");
            if (!video) Fact("captures.info.screen", image.Field("width") + " × " + image.Field("height"));
            if (video && CaptureDuration(item) is TimeSpan duration)
                Fact("captures.info.duration", duration.ToString("g"));
            footer.Children.Add(Stack(Txt(T("captures.info"), 14, true).MarginOf(0, 14, 0, 6), Box(info, CardFill, 6, Edge)));
        }
        var details = new DockPanel();
        var bottom = Scroll(footer);
        bottom.MaxHeight = 340;
        details.SizeChanged += (_, e) => bottom.MaxHeight = Math.Clamp(e.NewSize.Height * .52, 66, 340);
        DockPanel.SetDock(bottom, Dock.Bottom);
        details.Children.Add(bottom);
        details.Children.Add(picture.MarginOf(16, 8, 16, 12));
        return Above(Stack(bar, Rule()), details);
    }

    TimeSpan PlaybackPosition => silent?.Position ?? player?.Position ?? TimeSpan.Zero;

    void RefreshPosition(object? sender, EventArgs e)
    {
        if (playbackSlider == null || paused || playbackSlider.IsMouseCaptureWithin) return;
        updatingPosition = true;
        try { playbackSlider.Value = PlaybackPosition.TotalMilliseconds; }
        finally { updatingPosition = false; }
    }

    void StopPlayback()
    {
        playbackClock.Stop();
        playbackClock.Tick -= RefreshPosition;
        playbackSlider = null;
        silent?.Dispose();
        silent = null;
        var media = player;
        player = null;
        paused = false;
        playingId = null;
        media?.Close();
    }

    void PlayExport(string id, string file, CancellationToken ct)
    {
        StopPlayback();
        var media = new MediaElement
        {
            Source = new Uri(file), LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual,
            Stretch = Stretch.Uniform
        };
        player = media;
        playingId = id;
        playbackClock.Tick += RefreshPosition;
        playbackClock.Start();
        media.MediaEnded += (_, _) => { if (media == player) { StopPlayback(); DrawGallery(); } };
        media.MediaOpened += (_, _) => { if (media == player) DrawGallery(); };
        media.MediaFailed += (_, e) =>
        {
            if (media != player) return;
            var error = e.ErrorException;
            if (error.GetBaseException().HResult == unchecked((int)0xC00D11BA) && !ct.IsCancellationRequested)
            {
                var position = media.Position;
                player = null;
                media.Close();
                silent = new SilentPlayback(file, ct, failure =>
                {
                    StopPlayback();
                    DrawGallery();
                    if (failure != null) _ = OfferVideoAsync(failure, file, ct);
                });
                silent.Seek(position, paused);
                DrawGallery();
                return;
            }
            StopPlayback();
            DrawGallery();
            _ = OfferVideoAsync(error, file, ct);
        };
        DrawGallery();
        media.Play();
    }

    enum GalleryAction { Play, Copy, Save }

    async Task ExportAsync(JsonElement item, GalleryAction action)
    {
        if (client == null || activity == null || item.Str("phase") == "recording") return;
        var token = activity.Token;
        bool video = item.Str("kind") == "video";
        string captureId = item.Str("captureId");
        if (!exporting.Add(captureId)) return;
        try
        {
            var exportId = Guid.NewGuid();
            object options = video ? new { captureId, framed, touches, codec = "h264", exportId }
                                   : new { captureId, framed, exportId };
            var result = await client.PostAsync("/v0/capture-exports", options, token);
            if (token.IsCancellationRequested) return;
            string path = result.Field("export").Str("path");
            if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException();
            if (action == GalleryAction.Play)
            {
                if (chosenCapture == captureId && (inLibrary || galleryWindow != null)) PlayExport(captureId, path, token);
            }
            else if (action == GalleryAction.Copy)
            {
                Clipboard.SetImage(await Task.Run(() => LoadCaptureImage(path), token));
                GalleryNotice(T("copied"));
            }
            else
            {
                await SaveCaptureAsync(path, video, token);
            }
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                GalleryNotice(error is COMException ? T("copy.error") : ErrorText(error));
        }
        finally
        {
            exporting.Remove(captureId);
            if (!token.IsCancellationRequested) DrawGallery();
        }
    }

    async Task SaveCaptureAsync(string path, bool video, CancellationToken token)
    {
        var picker = new SaveFileDialog
        {
            Title = T("captures.save"), FileName = Path.GetFileName(path),
            Filter = video ? "MP4|*.mp4" : "PNG|*.png", OverwritePrompt = true
        };
        if (picker.ShowDialog(galleryWindow ?? Window) != true) return;
        if (!StringComparer.OrdinalIgnoreCase.Equals(path, picker.FileName))
        {
            var destination = picker.FileName;
            await Task.Run(() => File.Copy(path, destination, true), token);
        }
        GalleryNotice(T("saved"));
    }

    async Task OfferVideoAsync(Exception failure, string file, CancellationToken ct)
    {
        var owner = galleryWindow ?? Window;
        var message = T(failure.GetBaseException().HResult == unchecked((int)0xC00D11BA)
            ? "captures.audio_missing" : "captures.play_failed");
        try
        {
            if (!ct.IsCancellationRequested &&
                MessageBox.Show(owner, message, T("captures.title"), MessageBoxButton.YesNo,
                    MessageBoxImage.Information, MessageBoxResult.No) == MessageBoxResult.Yes)
                await SaveCaptureAsync(file, true, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { if (!ct.IsCancellationRequested) GalleryNotice(ErrorText(error)); }
    }

    void RemoveCapture(JsonElement item)
    {
        if (item.Str("phase") == "recording") return;
        if (MessageBox.Show(galleryWindow ?? Window, T("gallery.deleteQuestion") + Environment.NewLine + item.Str("name"),
            T("captures.delete"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            _ = DeleteCaptureAsync(item.Str("captureId"));
    }

    async Task DeleteCaptureAsync(string captureId)
    {
        if (client == null || activity == null) return;
        var token = activity.Token;
        try
        {
            await client.PostAsync("/v0/capture-deletions", new { captureIds = new[] { captureId } }, token);
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) GalleryNotice(ErrorText(error));
        }
    }

    async Task EndRecordingAsync(string captureId)
    {
        if (client == null || activity == null) return;
        var token = activity.Token;
        try
        {
            var result = await client.PostAsync("/v0/capture-stops", new { captureId }, token);
            if (!token.IsCancellationRequested)
                GalleryNotice(T(result.Field("capture").Str("phase") == "ready" ? "record.saved" : "gallery.interrupted"));
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) GalleryNotice(ErrorText(error));
        }
    }
}
