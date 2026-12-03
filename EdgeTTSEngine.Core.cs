using System.Net;

namespace EdgeTTS;

public sealed partial class EdgeTTSEngine : IDisposable
{
    private int isDisposed;

    public EdgeTTSEngine
    (
        string?         cacheFolder = null,
        string?         voiceFolder = null,
        Action<string>? logHandler  = null
    )
    {
        if (!string.IsNullOrWhiteSpace(cacheFolder))
            CacheFolder = cacheFolder;

        if (!string.IsNullOrWhiteSpace(voiceFolder))
            VoiceFolder = voiceFolder;

        LogHandler = logHandler;
    }

    public bool IsDisposed => Volatile.Read(ref isDisposed) != 0;

    public string CacheFolder { get; init; } = Path.Combine
    (
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EdgeTTSCache"
    );

    public string          VoiceFolder { get; init; } = AppContext.BaseDirectory;
    public Action<string>? LogHandler  { get; init; }

    public IWebProxy? Proxy { get; set; }

    private TimeSpan synthesisTimeout = TimeSpan.FromSeconds(10);

    public TimeSpan SynthesisTimeout
    {
        get => synthesisTimeout;
        set
        {
            if (value <= TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(value));

            synthesisTimeout = value;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) != 0)
            return;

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
