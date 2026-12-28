using System.Windows.Media.Effects;

namespace TrailDesktop;

// The device's real shell, as the daemon resolves it: artwork, the display opening and what covers it.
// Never synthesized. A device without one shows its bare screen.
sealed class DeviceFrame
{
    public sealed record Layer(BitmapSource Image, Rect Place);

    public Size Size { get; init; }
    public Rect Display { get; init; }
    // Where the case itself lies: the frame keeps room around it for the buttons.
    public Rect Body { get; init; }
    public double BodyCorner { get; init; }
    public CornerRadius Corners { get; init; }
    // Clockwise quarter turns of the content the shell was drawn for.
    public int Turns { get; init; }
    public IReadOnlyList<Layer> Underlays { get; init; } = [];
    public IReadOnlyList<Layer> Overlays { get; init; } = [];
    public BitmapSource? Mask { get; init; }

    public static DeviceFrame Read(JsonElement descriptor, Func<string, byte[]> asset)
    {
        var size = new Size(Number(descriptor.Field("frameSize"), "width"), Number(descriptor.Field("frameSize"), "height"));
        var display = Area(descriptor.Field("displayRect"));
        if (!(size.Width > 0 && size.Height > 0 && display.Width > 0 && display.Height > 0) ||
            !new Rect(size).Contains(display)) throw new InvalidDataException();
        var radii = descriptor.Field("cornerRadii");
        List<Layer> under = [], over = [], masks = [];
        var occluded = new List<bool>();
        foreach (var item in descriptor.Items("layers"))
        {
            var layer = new Layer(Decode(asset(item.Str("sha256")), Area(item.Field("sourceRect"))), Area(item.Field("destinationRect")));
            switch (item.Str("role"))
            {
                case "shell_underlay": under.Add(layer); break;
                case "shell_overlay": over.Add(layer); break;
                case "display_mask":
                    masks.Add(layer);
                    occluded.Add(item.Str("maskPolarity") == "occluded_alpha");
                    break;
            }
        }
        var rotation = descriptor.Field("screenGeometry").Field("display").Field("contentRotation");
        var (body, corner) = under.Count == 0 ? (new Rect(size), 0) : Case(under[0], size);
        return new DeviceFrame
        {
            Size = size,
            Display = display,
            Body = body,
            BodyCorner = corner,
            Corners = new(Number(radii, "topLeft"), Number(radii, "topRight"), Number(radii, "bottomRight"), Number(radii, "bottomLeft")),
            Turns = rotation.ValueKind == JsonValueKind.Number ? (rotation.GetInt32() % 4 + 4) % 4 : 0,
            Underlays = under,
            Overlays = over,
            Mask = masks.Count == 0 ? null : Visible(masks, occluded, display)
        };
    }

    public bool Fits(double width, double height)
    {
        double aspect = Display.Width / Display.Height;
        return width > 0 && height > 0 && Math.Abs(width / height - aspect) <= aspect * .02;
    }

    // The same shell drawn for content at another quarter turn.
    public DeviceFrame For(int turns)
    {
        int delta = (turns - Turns + 4) % 4;
        if (delta == 0) return this;
        var rotate = new RotateTransform(90 * delta);
        BitmapSource Turn(BitmapSource image)
        {
            var turned = new TransformedBitmap(image, rotate);
            turned.Freeze();
            return turned;
        }
        Layer[] Move(IReadOnlyList<Layer> layers) => [.. layers.Select(x => new Layer(Turn(x.Image), TurnRect(x.Place, Size, delta)))];
        return new DeviceFrame
        {
            Size = (delta & 1) == 1 ? new Size(Size.Height, Size.Width) : Size,
            Display = TurnRect(Display, Size, delta),
            Body = TurnRect(Body, Size, delta),
            BodyCorner = BodyCorner,
            Corners = TurnCorners(Corners, delta),
            Turns = turns,
            Underlays = Move(Underlays),
            Overlays = Move(Overlays),
            Mask = Mask == null ? null : Turn(Mask)
        };
    }

    internal static Rect TurnRect(Rect r, Size size, int turns)
    {
        for (; turns > 0; turns--)
        {
            r = new Rect(size.Height - r.Bottom, r.X, r.Height, r.Width);
            size = new Size(size.Height, size.Width);
        }
        return r;
    }

    internal static CornerRadius TurnCorners(CornerRadius c, int turns)
    {
        for (; turns > 0; turns--) c = new CornerRadius(c.BottomLeft, c.TopLeft, c.TopRight, c.BottomRight);
        return c;
    }

    static double Number(JsonElement value, string key) =>
        value.Field(key) is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : 0;

    static Rect Area(JsonElement r) =>
        new(Number(r, "x"), Number(r, "y"), Math.Max(0, Number(r, "width")), Math.Max(0, Number(r, "height")));

    static BitmapSource Decode(byte[] data, Rect source)
    {
        using var stream = new MemoryStream(data);
        BitmapSource image = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var crop = Rect.Intersect(source, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
        if (!crop.IsEmpty && crop.Width >= 1 && crop.Height >= 1 && (crop.Width < image.PixelWidth || crop.Height < image.PixelHeight))
            image = new CroppedBitmap(image, new Int32Rect((int)crop.X, (int)crop.Y, (int)crop.Width, (int)crop.Height));
        // Copy the pixels so the picture outlives its stream and moves between threads.
        var (pixels, stride) = Pixels(image);
        return Picture(pixels, image.PixelWidth, image.PixelHeight, stride);
    }

    static (byte[] Data, int Stride) Pixels(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        var data = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(data, stride, 0);
        return (data, stride);
    }

    static BitmapSource Picture(byte[] pixels, int width, int height, int stride)
    {
        var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        picture.Freeze();
        return picture;
    }

    // One alpha picture over the display opening: opaque where the screen shows.
    static BitmapSource Visible(List<Layer> masks, List<bool> occluded, Rect display)
    {
        int width = (int)Math.Round(display.Width), height = (int)Math.Round(display.Height);
        var output = new byte[width * height * 4];
        Array.Fill(output, (byte)255);
        for (int i = 0; i < masks.Count; i++)
        {
            var (alpha, stride) = Pixels(masks[i].Image);
            int columns = masks[i].Image.PixelWidth, rows = masks[i].Image.PixelHeight;
            var place = masks[i].Place;
            for (int y = 0; y < height; y++)
            {
                int row = (int)Math.Floor((y + .5 + display.Y - place.Y) * rows / place.Height);
                for (int x = 0; x < width; x++)
                {
                    int column = (int)Math.Floor((x + .5 + display.X - place.X) * columns / place.Width);
                    bool inside = row >= 0 && row < rows && column >= 0 && column < columns;
                    int covered = inside ? alpha[row * stride + column * 4 + 3] : 0;
                    int shown = occluded[i] ? 255 - covered : covered;
                    if (shown == 255) continue;
                    int at = (y * width + x) * 4;
                    // Premultiplied white.
                    byte value = (byte)(output[at] * shown / 255);
                    output[at] = output[at + 1] = output[at + 2] = output[at + 3] = value;
                }
            }
        }
        return Picture(output, width, height, width * 4);
    }

    // The case's straight edges and corner radius. The median ignores a button that sticks out.
    static (Rect Bounds, double Corner) Case(Layer shell, Size size)
    {
        var (data, stride) = Pixels(shell.Image);
        int width = shell.Image.PixelWidth, height = shell.Image.PixelHeight;
        bool Solid(int x, int y) => data[y * stride + x * 4 + 3] >= 200;
        double? Edge(int lines, int length, Func<int, int, bool> solid)
        {
            var found = new List<int>();
            for (int i = 0; i < 41; i++)
            {
                int line = (int)(lines * (.25 + .5 * i / 40));
                for (int p = 0; p < length; p++)
                    if (solid(line, p)) { found.Add(p); break; }
            }
            found.Sort();
            return found.Count == 0 ? null : found[found.Count / 2];
        }
        var left = Edge(height, width, (y, x) => Solid(x, y));
        var right = Edge(height, width, (y, x) => Solid(width - 1 - x, y));
        var top = Edge(width, height, Solid);
        var bottom = Edge(width, height, (x, y) => Solid(x, height - 1 - y));
        if (left is not { } l || right is not { } r || top is not { } t || bottom is not { } b || l + r >= width || t + b >= height)
            return (new Rect(size), 0);
        double sx = shell.Place.Width / width, sy = shell.Place.Height / height;
        // An arc of radius r leaves r(1 - 1/√2) empty along the corner's diagonal.
        int gap = 0;
        while (l + gap < width / 2 && t + gap < height / 2 && !Solid((int)l + gap, (int)t + gap)) gap++;
        return (new Rect(shell.Place.X + l * sx, shell.Place.Y + t * sy, (width - l - r) * sx, (height - t - b) * sy),
            gap * sx / (1 - Math.Sqrt(.5)));
    }
}

// The shell with the live screen in its opening, scaled together. The whole view turns with the device.
sealed class DeviceView : Canvas
{
    readonly Grid screen;
    readonly DeviceFrame? frame;
    readonly double corner;
    readonly List<(FrameworkElement View, Rect Place)> artwork = [];
    readonly Border? ring;
    // Fills the soft seam between the artwork and the screen, where the window would shine through.
    readonly Border? seam;

    // `corner`: the display's corner radius over its shorter side, for a device without a shell.
    public DeviceView(DeviceFrame? frame, Grid screen, double corner, string? ringBrush)
    {
        this.frame = frame;
        this.screen = screen;
        this.corner = corner;
        HorizontalAlignment = H.Center;
        VerticalAlignment = V.Center;
        if (ringBrush != null)
        {
            ring = new Border { BorderThickness = new Thickness(2), IsHitTestVisible = false };
            ring.SetResourceReference(Border.BorderBrushProperty, ringBrush);
            ring.Effect = new DropShadowEffect
            {
                Color = ((SolidColorBrush)Application.Current.FindResource(ringBrush)).Color,
                BlurRadius = 20, ShadowDepth = 0, Opacity = .75
            };
        }
        void Draw(IReadOnlyList<DeviceFrame.Layer> layers)
        {
            foreach (var layer in layers)
            {
                var image = new Image { Source = layer.Image, Stretch = Stretch.Fill, IsHitTestVisible = false };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                artwork.Add((image, layer.Place));
                Children.Add(image);
            }
        }
        if (ring != null) Children.Add(ring);
        if (frame != null)
        {
            Draw(frame.Underlays);
            Children.Insert(ring == null ? 0 : 1, seam = new Border { Background = Brushes.Black, IsHitTestVisible = false });
        }
        Children.Add(screen);
        if (frame != null) Draw(frame.Overlays);
        screen.OpacityMask = frame?.Mask is { } mask ? new ImageBrush(mask) { Stretch = Stretch.Fill } : null;
    }

    public void Release()
    {
        Children.Remove(screen);
        screen.OpacityMask = null;
        screen.Clip = null;
    }

    public void Fit(Size picture, Size available, int turns)
    {
        if ((turns & 1) == 1) available = new Size(available.Height, available.Width);
        var whole = frame?.Size ?? picture;
        double scale = Math.Min(available.Width / whole.Width, available.Height / whole.Height);
        if (!double.IsFinite(scale) || scale <= 0) return;
        Rect Map(Rect r) => new(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale);
        void Put(FrameworkElement view, Rect r)
        {
            SetLeft(view, r.X);
            SetTop(view, r.Y);
            view.Width = r.Width;
            view.Height = r.Height;
        }
        Width = whole.Width * scale;
        Height = whole.Height * scale;
        LayoutTransform = turns == 0 ? Transform.Identity : new RotateTransform(90 * turns);
        foreach (var (view, place) in artwork) Put(view, Map(place));
        var opening = Map(frame?.Display ?? new Rect(picture));
        Put(screen, opening);
        double bare = corner * Math.Min(opening.Width, opening.Height);
        var corners = frame == null ? new CornerRadius(bare) : new CornerRadius(frame.Corners.TopLeft * scale,
            frame.Corners.TopRight * scale, frame.Corners.BottomRight * scale, frame.Corners.BottomLeft * scale);
        screen.Clip = Rounded(opening.Size, corners);
        if (seam != null)
        {
            var under = opening;
            under.Inflate(1, 1);
            Put(seam, under);
            seam.CornerRadius = new CornerRadius(corners.TopLeft + 1, corners.TopRight + 1, corners.BottomRight + 1, corners.BottomLeft + 1);
        }
        if (ring == null) return;
        var body = Map(frame?.Body ?? new Rect(picture));
        body.Inflate(2, 2);
        Put(ring, body);
        ring.CornerRadius = new CornerRadius((frame == null ? bare : frame.BodyCorner * scale) + 2);
    }

    static Geometry Rounded(Size size, CornerRadius c)
    {
        double limit = Math.Min(size.Width, size.Height) / 2;
        double Limit(double r) => Math.Clamp(r, 0, limit);
        double tl = Limit(c.TopLeft), tr = Limit(c.TopRight), br = Limit(c.BottomRight), bl = Limit(c.BottomLeft);
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            void Arc(double x, double y, double r)
            {
                if (r > 0) g.ArcTo(new Point(x, y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            }
            g.BeginFigure(new Point(tl, 0), true, true);
            g.LineTo(new Point(size.Width - tr, 0), true, false);
            Arc(size.Width, tr, tr);
            g.LineTo(new Point(size.Width, size.Height - br), true, false);
            Arc(size.Width - br, size.Height, br);
            g.LineTo(new Point(bl, size.Height), true, false);
            Arc(0, size.Height - bl, bl);
            g.LineTo(new Point(0, tl), true, false);
            Arc(tl, 0, tl);
        }
        shape.Freeze();
        return shape;
    }
}

sealed partial class Shell
{
    sealed record StoredFrame(JsonElement Descriptor, Dictionary<string, byte[]> Assets);

    static string FramesPath => Path.Combine(Path.GetDirectoryName(OptionsPath)!, "DeviceFrames");
    readonly Dictionary<string, DeviceFrame> frames = [];
    DeviceFrame? turnedFrame;
    double screenCorner;
    bool resolvingFrame;

    // The shell for the picture on screen, or nothing when it is another panel's.
    DeviceFrame? VisibleFrame(Device target)
    {
        if (!frames.TryGetValue(target.Id, out var frame) || display.Source is not BitmapSource picture) return null;
        if (turnedFrame?.Turns != turns) turnedFrame = frame.For(turns);
        return turnedFrame.Fits(picture.PixelWidth, picture.PixelHeight) ? turnedFrame : null;
    }

    static string FramePath(string id) =>
        Path.Combine(FramesPath, string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_')) + ".json");

    // A known device shows its shell at once. While another Trail holds it, that memory is the only source.
    async Task FollowFrameAsync(Device d, CancellationToken ct)
    {
        turnedFrame = null;
        try
        {
            if (!frames.ContainsKey(d.Id))
            {
                var path = FramePath(d.Id);
                var known = await Task.Run(() =>
                {
                    if (!File.Exists(path)) return null;
                    var stored = JsonSerializer.Deserialize<StoredFrame>(File.ReadAllBytes(path))!;
                    return DeviceFrame.Read(stored.Descriptor, sha => stored.Assets[sha]);
                }, ct);
                if (ct.IsCancellationRequested) return;
                if (known != null) ShowFrame(d, known);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine("Stored device frame unreadable: " + error.GetType().Name); }
        if (!d.Eligible) return;
        await ResolveFrameAsync(d, ct);
        try
        {
            // The daemon may be downloading the artwork. It says here when it lands.
            await d.Api.ObserveAsync([new { topic = "deviceArt" }], landed =>
            {
                if (!ct.IsCancellationRequested && !frames.ContainsKey(d.Id)) _ = ResolveFrameAsync(d, ct);
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!ct.IsCancellationRequested) System.Diagnostics.Debug.WriteLine("Device art observation ended: " + error.GetType().Name);
        }
    }

    async Task ResolveFrameAsync(Device d, CancellationToken ct)
    {
        if (resolvingFrame) return;
        resolvingFrame = true;
        try
        {
            var descriptor = await d.Api.PostAsync("/v0/device-frames", new { deviceId = d.Id }, ct);
            var revision = descriptor.Str("revision");
            var assets = new Dictionary<string, byte[]>();
            foreach (var sha in descriptor.Items("layers").Select(x => x.Str("sha256")).Distinct())
                assets[sha] = await d.Api.AssetAsync("/v0/device-frame-assets", new { deviceId = d.Id, revision, sha256 = sha }, ct);
            var frame = await Task.Run(() => DeviceFrame.Read(descriptor, sha => assets[sha]), ct);
            if (ct.IsCancellationRequested) return;
            ShowFrame(d, frame);
            if (frame.Turns == 0) await Task.Run(() => StoreFrame(d.Id, new StoredFrame(descriptor, assets)), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!ct.IsCancellationRequested)
                System.Diagnostics.Debug.WriteLine($"Device frame unavailable: {error.GetType().Name} {(error as TrailException)?.Code}");
        }
        finally { resolvingFrame = false; }
    }

    void ShowFrame(Device d, DeviceFrame frame)
    {
        frames[d.Id] = frame;
        turnedFrame = null;
        if (d == device) Mirror();
    }

    static void StoreFrame(string id, StoredFrame frame)
    {
        var path = FramePath(id);
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(FramesPath);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(frame));
            File.Move(temporary, path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine("Device frame not stored: " + error.GetType().Name);
        }
    }
}
