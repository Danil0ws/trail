using System.Threading.Channels;

namespace TrailDesktop;

// The daemon accepts at most two pending controls. Keep just one in flight,
// including while opening. A socket owns its queue and acknowledgements.
internal sealed class StreamControls
{
    sealed class Control(object body, string? gesture, string? phase)
    {
        public object Body = body;
        public readonly string? Gesture = gesture, Phase = phase;
    }

    readonly Channel<Control> queue = Channel.CreateBounded<Control>(256);
    readonly object sync = new();
    Control? tail;
    string? waitingFor, requestType;
    TaskCompletionSource<bool>? response;

    public void Enqueue(object body) => Enqueue(body, null, null);

    void Enqueue(object body, string? gesture, string? phase)
    {
        lock (sync)
        {
            if (phase == "moved" && tail?.Phase == "moved" && tail.Gesture == gesture)
            {
                tail.Body = body;
                return;
            }
            var next = new Control(body, gesture, phase);
            if (queue.Writer.TryWrite(next)) tail = next;
            else queue.Writer.TryComplete(new TrailException("stream_overflow"));
        }
    }

    public void Acknowledge(JsonElement reply)
    {
        var type = reply.Str("type");
        lock (sync)
        {
            if (response == null || reply.Str("correlationId") != waitingFor) return;
            bool matches = requestType switch
            {
                "stream.open" => type == "stream.opened",
                "stream.requestKeyframe" => type == "stream.keyframeRequested",
                "stream.pointer" => type is "stream.pointerAccepted" or "stream.pointerRejected",
                "stream.command" => type is "stream.commandAccepted" or "stream.commandRejected",
                _ => false
            };
            if (matches) response.TrySetResult(type != "stream.pointerRejected");
        }
    }

    public async Task DrainAsync(Func<object, CancellationToken, Task> send, CancellationToken ct)
    {
        long sequence = 0;
        string? rejected = null;
        await foreach (var control in queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            JsonElement message;
            lock (sync)
            {
                if (tail == control) tail = null;
                if (control.Gesture != null && control.Gesture == rejected) continue;
                var body = control.Body;
                // Number on dequeue so coalesced moves never leave sequence gaps.
                if (body is Pointer point)
                {
                    if (point.Phase == "began") sequence = 0;
                    body = point.Frame(++sequence);
                }
                message = JsonSerializer.SerializeToElement(body);
                waitingFor = message.Str("requestId");
                requestType = message.Str("type");
                response = completion;
            }
            await send(message, ct).ConfigureAwait(false);
            try
            {
                if (!await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false))
                    rejected = control.Gesture;
            }
            catch (TimeoutException) { throw new TrailException("timeout"); }
        }
    }

    sealed record Pointer(string GestureId, string Phase, Point Position)
    {
        public object Frame(long gestureSequence) => new
        {
            type = "stream.pointer", requestId = MirrorStream.RequestId(), gestureId = GestureId, gestureSequence,
            contacts = new[] { new { id = 0, phase = Phase, point = new { x = Position.X, y = Position.Y } } }
        };
    }

    public void Contact(string gesture, string phase, Point point) =>
        Enqueue(new Pointer(gesture, phase, point), gesture, phase);
}
