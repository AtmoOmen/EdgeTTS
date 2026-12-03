using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EdgeTTS.Common;
using EdgeTTS.Models;
using EdgeTTS.Network;

namespace EdgeTTS;

public sealed partial class EdgeTTSEngine
{
    private readonly ConcurrentDictionary<AudioPlayer, byte> activePlayers = new();
    private readonly SemaphoreSlim[]                         cacheLocks    = CreateCacheLocks();
    private          CancellationTokenSource                 cancelSource  = new();

    private const int CACHE_LOCK_STRIPES = 64;

    private static SemaphoreSlim[] CreateCacheLocks()
    {
        var locks = new SemaphoreSlim[CACHE_LOCK_STRIPES];

        for (var i = 0; i < locks.Length; i++)
            locks[i] = new SemaphoreSlim(1, 1);

        return locks;
    }

    private CancellationToken GetStopToken()
    {
        while (true)
        {
            var source = Volatile.Read(ref cancelSource);

            try
            {
                return source.Token;
            }
            catch (ObjectDisposedException)
            {
                if (IsDisposed)
                    throw new ObjectDisposedException(nameof(EdgeTTSEngine));
            }
        }
    }

    private void Log
    (
        string message
    ) =>
        LogHandler?.Invoke($"[EdgeTTS] {message}");

    private async Task<string> GetOrCreateAudioFileAsync
    (
        string            text,
        EdgeTTSSettings   settings,
        CancellationToken cancellationToken
    )
    {
        text = SanitizeString(text, settings);

        var cacheKey = JsonSerializer.Serialize
        (
            new
            {
                Text = text,
                settings.Voice,
                settings.Speed,
                settings.Pitch
            }
        );
        var hash      = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey)));
        var cacheFile = Path.Combine(CacheFolder, $"{hash}.mp3");
        var cacheLock = cacheLocks[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(cacheFile) % CACHE_LOCK_STRIPES];

        await cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (File.Exists(cacheFile))
            {
                Log("使用缓存的语音文件");
                TouchCacheFile(cacheFile);
                return cacheFile;
            }

            Directory.CreateDirectory(CacheFolder);
            Log("开始合成语音");

            var stopWatch = new Stopwatch();
            stopWatch.Start();

            var content = await SynthesizeWithRetryAsync(settings, text, cancellationToken).ConfigureAwait(false);
            if (content.Length == 0)
                throw new IOException("语音合成返回空音频");

            var temporaryFile = $"{cacheFile}.{Guid.NewGuid():N}.tmp";

            try
            {
                await File.WriteAllBytesAsync(temporaryFile, content, cancellationToken).ConfigureAwait(false);
                File.Move(temporaryFile, cacheFile, true);

                stopWatch.Stop();
                Log($"语音合成完成, 耗时: {stopWatch.ElapsedMilliseconds:F2}ms");
                Log($"已将语音保存到缓存文件: {cacheFile}");
            }
            finally
            {
                if (File.Exists(temporaryFile))
                    File.Delete(temporaryFile);
            }

            return cacheFile;
        }
        finally
        {
            cacheLock.Release();
        }
    }

    /// <summary>刷新缓存使用时间</summary>
    private void TouchCacheFile
    (
        string cacheFile
    )
    {
        try
        {
            File.SetLastWriteTimeUtc(cacheFile, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            Log($"刷新缓存时间失败: {ex.Message}");
        }
    }

    private static string SanitizeString
    (
        string          text,
        EdgeTTSSettings settings
    )
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        foreach (var (word, phoneme) in settings.PhonemeReplacements)
            text = text.Replace(word, phoneme);

        return SecurityElement.Escape(text.Replace('：', ':'));
    }

    private async Task<byte[]> SynthesizeWithRetryAsync
    (
        EdgeTTSSettings   settings,
        string            text,
        CancellationToken cancellationToken
    )
    {
        Exception? lastException = null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var       timeout    = SynthesisTimeout;

        if (timeout != Timeout.InfiniteTimeSpan)
            timeoutCts.CancelAfter(timeout);

        var token = timeoutCts.Token;

        try
        {
            for (var retry = 0; retry < 10; retry++)
                try
                {
                    using var ws = await EdgeTTSWebSocket.CreateWebSocketAsync(Proxy, token).ConfigureAwait(false);
                    return await AzureWSSynthesiser.SynthesisAsync
                                                   (
                                                       ws,
                                                       text,
                                                       settings.Speed,
                                                       settings.Pitch,
                                                       100,
                                                       settings.Voice,
                                                       token
                                                   )
                                                   .ConfigureAwait(false);
                }
                catch (Exception ex) when (IsTransientSynthesisError(ex))
                {
                    lastException = ex;
                    if (retry == 9)
                        break;

                    Log($"语音合成失败, 正在重试 ({retry + 1}/10): {ex.Message}");
                    await Task.Delay(1000 * (retry + 1), token).ConfigureAwait(false);
                }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"语音合成超时 ({SynthesisTimeout.TotalSeconds:0} 秒)");
        }

        throw new IOException("语音合成失败, 已达到最大重试次数", lastException);
    }

    private static bool IsTransientSynthesisError
    (
        Exception exception
    )
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is IOException or WebSocketException)
                return true;
        }

        return false;
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(IsDisposed, typeof(EdgeTTSEngine));
}
