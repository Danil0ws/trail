using System.Text.Json;
using TrailDesktop;
using System.Threading.Channels;
using System.Windows;


static void Expect<T>(T expected, T actual, string behavior)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{behavior}: expected {expected}, got {actual}.");
}

static void CaptureDatesUseTheFoundationEpochOrAnAbsoluteTimestamp()
{
    var epoch = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    var snapshot = JsonSerializer.SerializeToElement(new { createdAt = 1.25, video = new { durationMilliseconds = 2500 } });
    Expect(epoch.AddSeconds(1.25).LocalDateTime, Shell.CaptureDate(snapshot), "Numeric date");
    Expect(TimeSpan.FromSeconds(2.5), Shell.CaptureDuration(snapshot), "Video duration");
    var iso = JsonSerializer.SerializeToElement(new { createdAt = "2001-01-01T01:00:00+01:00" });
    Expect(epoch.LocalDateTime, Shell.CaptureDate(iso), "ISO date");
    Expect(null, Shell.CaptureDuration(iso), "Image without duration");
    var malformed = JsonSerializer.SerializeToElement(new { createdAt = 1e30, video = new { durationMilliseconds = -1 } });
    Expect(null, Shell.CaptureDate(malformed), "Out-of-range date");
    Expect(null, Shell.CaptureDuration(malformed), "Negative video duration");
}

static void StoppingAScenarioDoesNotMarkTheInterruptedStepAsFailed()
{
    var stopped = JsonSerializer.SerializeToElement(new { verdict = "failed", code = "cancelled" });
    var failed = JsonSerializer.SerializeToElement(new { verdict = "failed", code = "timeout" });
    Expect("cancelled", Shell.StepVerdict(stopped), "Stopped step");
    Expect("failed", Shell.StepVerdict(failed), "Failed step");
}

static void ThePillTracksSelectionIndependentlyOfTheObservedApp()
{
    const string first = "com.example.app", second = "com.example.other";
    var context = new AppContextState();
    static JsonElement Observe(string? selected, string? observed, string presence, string? hint = null) =>
        JsonSerializer.SerializeToElement(new
        {
            selectedApplicationId = selected,
            surfaceApplicationId = observed,
            surface = observed == null ? "unknown" : "application",
            visibleApplicationIds = observed == null ? Array.Empty<string>() : [observed],
            applicationPresence = new
            {
                origin = "unresolved",
                presence,
                observedApplicationId = observed,
                hint = hint == null ? null : new { applicationId = hint, revision = new { generation = 1, sequence = 1 } }
            }
        });
    static JsonElement Inventory(bool system = false) => JsonSerializer.SerializeToElement(new
    {
        applications = new[]
        {
            new { applicationId = first, name = "Example App", system = false },
            new { applicationId = second, name = "Other App", system }
        }
    });

    var arrival = Observe(null, first, "unknown", first);
    context.ApplyContext(arrival);
    Expect(new AppBar(first, first, null, null, null), context.Bar, "A surface alone has no lifecycle action");
    Expect(true, context.UpdateInventory(Inventory()), "The app name can arrive later");
    var observed = new AppBar(first, "Example App", null, null, null);
    Expect(observed, context.Bar, "Unselected foreground app after connection");
    Expect(false, context.ApplyContext(arrival), "Repeated observation");
    Expect(true, context.ApplyContext(Observe(first, first, "unknown", first)), "Same ID gets selected");
    Expect(new AppBar(first, "Example App", first, "unknown", null), context.Bar, "Explicit choice without a different hint");
    Expect(true, context.ApplyContext(arrival), "Same ID returns to observation only");
    Expect(observed, context.Bar, "Selection cleared");
    foreach (var presence in new[] { "foreground", "visible", "obscured", "unknown" })
    {
        context.ApplyContext(Observe(first, first, presence));
        Expect(new AppBar(first, "Example App", first, presence, null), context.Bar, presence);
    }
    context.ApplyContext(Observe(first, null, "background"));
    Expect(new AppOffer("application.presence.background", "activate", first), context.Bar.Offer, "Background app");
    context.ApplyContext(Observe(first, null, "not-running"));
    Expect(new AppOffer("application.presence.not_running", "launch", first), context.Bar.Offer, "Stopped app");
    context.ApplyContext(Observe(first, second, "unknown"));
    Expect(null, context.Bar.Offer, "The observed ID is not a switch hint");
    Expect(true, context.ApplyContext(Observe(first, second, "unknown", second)), "Hint arrives for the same selection");
    Expect(new AppOffer("app_pill.hint %@", "select", second, "Other App"), context.Bar.Offer, "Switch targets the hint");
    Expect(first, context.Bar.SelectedId, "A hint cannot change the selection");
    Expect(true, context.UpdateInventory(Inventory(system: true)), "A system app is never offered for selection");
    Expect(new AppOffer("application.presence.background", "launch", first), context.Bar.Offer, "Open without relaunch");
    context.ApplyContext(Observe(first, first, "unknown", first));
    Expect(null, context.Bar.Offer, "No suggestion for the same app");
    context.ApplyContext(JsonSerializer.SerializeToElement(new
    {
        surfaceApplicationId = second,
        applicationPresence = new { observedApplicationId = first, presence = "unknown" }
    }));
    Expect(observed, context.Bar, "The presence observation takes precedence over the surface");
    context.ApplyContext(JsonSerializer.SerializeToElement(new { surfaceApplicationId = second }));
    Expect(new AppBar(second, "Other App", null, null, null), context.Bar, "Surface without a selection or presence");
    context.ApplyContext(Observe(null, null, "unknown"));
    Expect(default(AppBar), context.Bar, "Empty observation clears the previous app");
}

static void DeviceTimeUsesTheObservedInstantAndTheDeviceZone()
{
    static JsonElement Settings(object? time, string zone) =>
        JsonSerializer.SerializeToElement(new { deviceTime = time, effectiveTimeZone = zone });
    var instant = new DateTimeOffset(2023, 7, 8, 2, 45, 30, TimeSpan.Zero);
    var epoch = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    var numeric = Settings((instant - epoch).TotalSeconds, "America/Sao_Paulo");
    var iso = Settings(instant.ToOffset(TimeSpan.FromHours(2)).ToString("O"), "America/Sao_Paulo");
    var original = UI.Language;
    try
    {
        foreach (var lang in new[] { "en", "pt-BR", "zh-Hans" })
        {
            UI.Language = lang;
            string expected = instant.AddHours(-3).ToString("t", System.Globalization.CultureInfo.GetCultureInfo(lang));
            Expect(expected, Shell.DeviceTime(numeric), "Foundation seconds in the device zone");
            Expect(expected, Shell.DeviceTime(iso), "Absolute time in the device zone");
        }
        Expect(instant.ToString("t", UI.LanguageCulture), Shell.DeviceTime(Settings(instant, "UTC")), "Zone change");
        Expect(null, Shell.DeviceTime(Settings(null, "UTC")), "Missing time");
        Expect(null, Shell.DeviceTime(Settings(0, "")), "Missing device zone");
        Expect(null, Shell.DeviceTime(Settings(0, "Invalid/Zone")), "Bad device zone");
        Expect(null, Shell.DeviceTime(Settings(1e30, "UTC")), "Out of range");
        Expect(null, Shell.DeviceTime(Settings("invalid", "UTC")), "Malformed timestamp");
        Expect(null, Shell.DeviceTime(Settings("2001-01-01T00:00:00", "UTC")), "No offset for an absolute time");
    }
    finally { UI.Language = original; }
}

static void AStillFrameOccupiesTheWholeMediaInterval()
{
    var time = new ManualPlaybackTime();
    var timeline = new PlaybackTimeline(time);
    var media = TimeSpan.FromSeconds(1);
    var capture = TimeSpan.FromMilliseconds(2441);
    timeline.Seek(TimeSpan.Zero);
    timeline.Start(TimeSpan.Zero);
    time.Advance(420);
    Expect(TimeSpan.FromMilliseconds(420), timeline.Position, "Position advances without another sample");
    timeline.Pause();
    time.Advance(1100);
    Expect(TimeSpan.FromMilliseconds(420), timeline.Position, "Pausing freezes the playhead");
    timeline.Start(timeline.Position);
    time.Advance(130);
    Expect(TimeSpan.FromMilliseconds(550), timeline.Position, "Resume includes the held interval");
    timeline.Seek(capture * .55);
    timeline.Duration = media;
    Expect(media, timeline.Position, "A shorter MP4 bounds the presentation time");
    Expect(media.Ticks - 1, SilentVideo.SeekTicks(capture * .55, media), "The end is outside the seekable range");
    Expect(0L, SilentVideo.SeekTicks(TimeSpan.Zero, media), "Rewind");
    Expect(0L, SilentVideo.SeekTicks(media, TimeSpan.Zero), "Empty media has no seekable interval");
    timeline.Seek(media * .55);
    time.Advance(200);
    Expect(TimeSpan.FromMilliseconds(550), timeline.Position, "Paused seek holds the requested instant");
    timeline.Start(timeline.Position);
    time.Advance(600);
    Expect(media, timeline.Position, "Presentation stops at the end of the file");

    var tail = TimeSpan.FromMilliseconds(5871);
    timeline.Duration = tail;
    timeline.Seek(TimeSpan.FromSeconds(4));
    timeline.Start(timeline.Position);
    time.Advance(1200);
    Expect(TimeSpan.FromMilliseconds(5200), timeline.Position, "The last frame can last past its timestamp");
    timeline.Pause();
    Expect(TimeSpan.FromMilliseconds(5200).Ticks, SilentVideo.SeekTicks(timeline.Position, tail), "Seek inside the held frame");
}

static void SurfaceRotationAccountsForOrientationLockedContent()
{
    Expect(1, Shell.RelativeTurns(2, 1), "Landscape content on an upside-down device");
    Expect(3, Shell.RelativeTurns(0, 1), "Landscape content on an upright device");
    for (int turns = 0; turns < 4; ++turns)
        Expect(0, Shell.RelativeTurns(turns, turns), "Content already matches the device");
}

static void OnlyAnInterruptedSubscriptionGetsABoundedRetry()
{
    var policy = new TrailClient.ObservationRecovery(2);
    static JsonElement End(string id, string reason, bool retryable = false, string code = "") =>
        JsonSerializer.SerializeToElement(new { type = "observe.unsubscribed", id, reason, error = new { retryable, code } });

    void Terminal(JsonElement item, string code)
    {
        try { policy.Next(item, 1000); }
        catch (TrailException error)
        {
            Expect(code, error.Code, "Terminal observation error");
            return;
        }
        throw new InvalidOperationException("Unexpected resubscription.");
    }

    var retired = End("1", "sourceEnded");
    Expect((1, 0), policy.Next(retired, 0), "Recover one topic immediately");
    Expect((1, 100), policy.Next(retired, 10), "Back off");
    Expect((0, 0), policy.Next(End("0", "error", true), 20), "Separate retry budgets");
    Expect((1, 300), policy.Next(retired, 120), "Third attempt");
    Expect((1, 800), policy.Next(retired, 430), "Last attempt");
    Terminal(retired, "host_transport_unavailable");
    Terminal(End("0", "error", true, "daemon_unavailable"), "daemon_unavailable");
    Terminal(End("0", "deviceGone", true, "device_not_found"), "device_not_found");
    Terminal(End("0", "error", false, "permission_denied"), "permission_denied");
    Terminal(End("2", "sourceEnded", false, "invalid_request"), "invalid_request");
    Expect((1, 0), policy.Next(retired, 4000), "Stable subscription can recover again");
}

static async Task StreamControlsWaitForTheirOwnReplyAndKeepGestureBoundaries()
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var ct = stop.Token;
    var controls = new StreamControls();
    var writes = Channel.CreateUnbounded<JsonElement>();
    Task Send(object frame, CancellationToken token)
    {
        writes.Writer.TryWrite(JsonSerializer.SerializeToElement(frame));
        return Task.CompletedTask;
    }
    void Reply(JsonElement request, string type) =>
        controls.Acknowledge(JsonSerializer.SerializeToElement(new { type, correlationId = request.Str("requestId") }));

    controls.Enqueue(new { type = "stream.open", requestId = "open" });
    controls.Contact("first", "began", new Point(.5, .6));
    for (int i = 1; i <= 1000; ++i)
        controls.Contact("first", "moved", new Point(.5, .6 - i / 10000.0));
    controls.Contact("first", "ended", new Point(.5, .5));
    controls.Contact("next", "began", new Point(.5, .4));
    controls.Contact("next", "moved", new Point(.5, .3));
    controls.Contact("next", "cancelled", new Point(.5, .3));
    for (int i = 0; i < 70; ++i)
        controls.Enqueue(new { type = "stream.command", requestId = i.ToString(), command = "type", text = "a" });
    controls.Enqueue(new { type = "stream.requestKeyframe", requestId = "frame" });
    var draining = controls.DrainAsync(Send, ct);
    var opening = await writes.Reader.ReadAsync(ct);
    Reply(opening, "stream.statistics");
    Reply(opening, "stream.commandAccepted");
    controls.Acknowledge(JsonSerializer.SerializeToElement(new { type = "stream.opened", correlationId = "other" }));
    Expect(false, writes.Reader.TryPeek(out _), "An unrelated reply does not release the queue");
    Reply(opening, "stream.opened");
    foreach (var (phase, number, y) in new[] { ("began", 1, .6), ("moved", 2, .5), ("ended", 3, .5) })
    {
        var pointer = await writes.Reader.ReadAsync(ct);
        Expect("first", pointer.Str("gestureId"), "Gesture identity");
        Expect((long)number, pointer.Field("gestureSequence").GetInt64(), "Contiguous gesture sequence");
        var contact = pointer.Field("contacts")[0];
        Expect(phase, contact.Str("phase"), "Pointer phase");
        Expect(y, contact.Field("point").Field("y").GetDouble(), "Latest position");
        Expect(false, writes.Reader.TryPeek(out _), "Wait for the previous response");
        Reply(pointer, "stream.pointerAccepted");
    }
    var rejected = await writes.Reader.ReadAsync(ct);
    Expect("next", rejected.Str("gestureId"), "Next gesture");
    Expect(1, rejected.Field("gestureSequence").GetInt32(), "Reset gesture sequence");
    Reply(rejected, "stream.pointerRejected");
    for (int i = 0; i < 70; ++i)
    {
        var key = await writes.Reader.ReadAsync(ct);
        Expect(i.ToString(), key.Str("requestId"), "Keyboard order");
        Expect(false, writes.Reader.TryPeek(out _), "Only one pending command");
        Reply(key, i == 0 ? "stream.commandRejected" : "stream.commandAccepted");
    }
    var last = await writes.Reader.ReadAsync(ct);
    Expect("frame", last.Str("requestId"), "Keyframe request");
    stop.Cancel();
    try { await draining; }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
    throw new InvalidOperationException("Closing the session must cancel an outstanding acknowledgement.");
}

static void WheelTicksMoveFivePercentInEitherDirection()
{
    double last = .5, distance = double.MaxValue;
    for (int step = 1; step <= 6; ++step)
    {
        var current = Shell.WheelFrame(.5, .45, step);
        Expect(true, current < last && last - current < distance, "Motion decelerates");
        distance = last - current;
        last = current;
    }
    Expect(.45, last, "Reaches the target");
    Expect(last, Shell.WheelFrame(.5, .45, 7), "Final frame is stationary");
    var position = .5;
    for (int i = 0; i < 3; ++i)
    {
        position = Shell.ScrollPosition(position, -120);
        Expect(.45, position, "One notch down");
        position = Shell.ScrollPosition(position, 120);
        Expect(.5, position, "One notch up");
    }
    Expect(0d, Shell.ScrollPosition(.01, -120), "Upper bound");
    Expect(1d, Shell.ScrollPosition(.99, 120), "Lower bound");
}

WheelTicksMoveFivePercentInEitherDirection();
await StreamControlsWaitForTheirOwnReplyAndKeepGestureBoundaries();

CaptureDatesUseTheFoundationEpochOrAnAbsoluteTimestamp();
StoppingAScenarioDoesNotMarkTheInterruptedStepAsFailed();
ThePillTracksSelectionIndependentlyOfTheObservedApp();
AStillFrameOccupiesTheWholeMediaInterval();
DeviceTimeUsesTheObservedInstantAndTheDeviceZone();
SurfaceRotationAccountsForOrientationLockedContent();
OnlyAnInterruptedSubscriptionGetsABoundedRetry();
Console.WriteLine("Trail Desktop regression checks passed.");

sealed class ManualPlaybackTime : TimeProvider
{
    long timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => timestamp;
    public void Advance(int milliseconds) => timestamp += milliseconds * TimeSpan.TicksPerMillisecond;
}
