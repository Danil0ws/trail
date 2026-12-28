namespace TrailDesktop;

// A frame can stay on screen for seconds. Playback time advances between
// samples and freezes at the exact position where playback was paused.
internal sealed class PlaybackTimeline(TimeProvider time)
{
    long? started;
    TimeSpan offset;
    public TimeSpan? Duration { get; set; }
    public TimeSpan Position
    {
        get
        {
            var elapsed = started is { } timestamp ? time.GetElapsedTime(timestamp) : TimeSpan.Zero;
            var current = offset + elapsed;
            return Duration is { } length && length < current ? length : current;
        }
    }

    public void Start(TimeSpan position)
    {
        if (started.HasValue) return;
        offset = position;
        started = time.GetTimestamp();
    }

    public void Pause() => Seek(Position);

    public void Seek(TimeSpan position)
    {
        started = null;
        offset = position;
    }
}

// MediaElement can require an audio endpoint even for silent recordings.
// Keep one decoder active and apply backpressure at the WPF dispatcher.
sealed class SilentPlayback(string file, CancellationToken lifetime, Action<Exception?> ended) : IDisposable
{
    public Image Picture { get; } = new() { Stretch = Stretch.Uniform };
    readonly PlaybackTimeline timeline = new(TimeProvider.System);
    public TimeSpan Position => timeline.Position;
    public TimeSpan? Duration => timeline.Duration;
    public event Action? DurationKnown;
    CancellationTokenSource? active;
    Task pending = Task.CompletedTask;

    public void SetPaused(bool paused)
    {
        Cancel();
        if (!paused) Start(false);
    }

    public void Seek(TimeSpan position, bool paused)
    {
        Cancel();
        timeline.Seek(position);
        Start(paused);
    }

    void Start(bool singleFrame)
    {
        active = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        pending = PlayAsync(pending, active, Position, singleFrame);
    }

    async Task PlayAsync(Task previous, CancellationTokenSource request, TimeSpan start, bool singleFrame)
    {
        var token = request.Token;
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            var dispatcher = Picture.Dispatcher;
            await new SilentVideo(file).PlayAsync((frame, time) =>
            {
                dispatcher.Invoke(() =>
                {
                    if (token.IsCancellationRequested) return;
                    Picture.Source = frame;
                    if (singleFrame)
                    {
                        timeline.Seek(time);
                        request.Cancel();
                    }
                    else timeline.Start(time);
                }, DispatcherPriority.Render, token);
            }, token, start, length =>
            {
                dispatcher.Invoke(() =>
                {
                    if (token.IsCancellationRequested || timeline.Duration == length) return;
                    timeline.Duration = length;
                    DurationKnown?.Invoke();
                }, DispatcherPriority.Render, token);
            });
            if (!token.IsCancellationRequested)
            {
                timeline.Seek(timeline.Duration ?? timeline.Position);
                ended(null);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) ended(error);
        }
        finally
        {
            if (active == request) active = null;
            request.Dispose();
        }
    }

    void Cancel()
    {
        timeline.Pause();
        active?.Cancel();
        active = null;
    }

    public void Dispose()
    {
        Cancel();
        Picture.Source = null;
    }
}
