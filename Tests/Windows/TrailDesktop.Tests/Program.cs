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

static void OpeningAStoppedAppLaunchesIt()
{
    Expect("launch", Shell.OpenOperation("not-running"), "Stopped app");
    foreach (var state in new[] { "foreground", "visible", "background", "obscured", "unknown" })
        Expect("activate", Shell.OpenOperation(state), state);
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
OpeningAStoppedAppLaunchesIt();
SurfaceRotationAccountsForOrientationLockedContent();
OnlyAnInterruptedSubscriptionGetsABoundedRetry();
Console.WriteLine("Trail Desktop regression checks passed.");
