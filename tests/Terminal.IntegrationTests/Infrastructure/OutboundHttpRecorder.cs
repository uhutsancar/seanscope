namespace Terminal.IntegrationTests.Infrastructure;

public sealed class OutboundHttpRecorder
{
    private int calls;

    public int Calls => Volatile.Read(ref calls);

    public HttpMessageHandler CreateHandler() => new RecordingHandler(this);

    private sealed class RecordingHandler(OutboundHttpRecorder owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref owner.calls);
            throw new InvalidOperationException($"Tests must not call external hosts ({request.RequestUri?.Host}).");
        }
    }
}
