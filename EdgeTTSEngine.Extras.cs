namespace EdgeTTS;

public sealed partial class EdgeTTSEngine
{
    public void Stop()
    {
        ThrowIfDisposed();

        foreach (var player in activePlayers.Keys)
            player.Stop();

        var previous = Interlocked.Exchange(ref cancelSource, new CancellationTokenSource());

        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // ignored
        }
        finally
        {
            previous.Dispose();
        }
    }
}
