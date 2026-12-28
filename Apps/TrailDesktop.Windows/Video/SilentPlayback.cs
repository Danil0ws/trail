namespace TrailDesktop;

// MediaElement can require an audio endpoint even for silent recordings.
// Keep one decoder active and apply backpressure at the WPF dispatcher.
sealed class SilentPlayback(string file, CancellationToken lifetime, Action<Exception?> ended) : IDisposable
{
    public Image Picture { get; } = new() { Stretch = Stretch.Uniform };
    public TimeSpan Position { get; private set; }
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
        Position = position;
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
                    Position = time;
                    if (singleFrame) request.Cancel();
                }, DispatcherPriority.Render, token);
            }, token, start);
            if (!token.IsCancellationRequested) ended(null);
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
        active?.Cancel();
        active = null;
    }

    public void Dispose()
    {
        Cancel();
        Picture.Source = null;
    }
}
