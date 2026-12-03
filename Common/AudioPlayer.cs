using NAudio.Wave;

namespace EdgeTTS.Common;

public sealed class AudioPlayer : IDisposable, IAsyncDisposable
{
    private readonly AudioFileReader      audioFile;
    private readonly IWavePlayer          waveOut;
    private readonly TaskCompletionSource playbackStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private          int                  isDisposed;

    public AudioPlayer
    (
        string filePath,
        int    audioDeviceID = -1
    )
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Path is null or empty", nameof(filePath));

        if (!File.Exists(filePath))
            throw new FileNotFoundException("Audio file not found", filePath);

        audioFile = new AudioFileReader(filePath);

        if (audioDeviceID >= 0 && audioDeviceID < WaveOut.DeviceCount)
        {
            try
            {
                waveOut = new WaveOutEvent { DeviceNumber = audioDeviceID };
            }
            catch
            {
                try
                {
                    waveOut = new DirectSoundOut();
                }
                catch
                {
                    waveOut = new WaveOutEvent();
                }
            }
        }
        else
        {
            try
            {
                waveOut = new DirectSoundOut();
            }
            catch
            {
                waveOut = new WaveOutEvent();
            }
        }

        waveOut.PlaybackStopped += WaveOut_PlaybackStopped;
    }

    public bool IsPlaying => waveOut.PlaybackState == PlaybackState.Playing;

    public TimeSpan CurrentPosition => audioFile.CurrentTime;

    public TimeSpan Duration => audioFile.TotalTime;

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) != 0)
            return;

        try
        {
            waveOut.Stop();
        }
        catch
        {
            // ignored
        }

        waveOut.PlaybackStopped -= WaveOut_PlaybackStopped;
        waveOut.Dispose();
        audioFile.Dispose();
        playbackStopped.TrySetResult();
    }

    private void WaveOut_PlaybackStopped
    (
        object?          sender,
        StoppedEventArgs e
    ) =>
        playbackStopped.TrySetResult();

    public static async Task PlayAudioAsync
    (
        string            filePath,
        int               volume            = 100,
        int               audioDeviceID     = -1,
        CancellationToken cancellationToken = default
    )
    {
        await using var player = new AudioPlayer(filePath, audioDeviceID);
        await player.PlayAsync(volume, cancellationToken).ConfigureAwait(false);
    }

    public void Stop()
    {
        if (Volatile.Read(ref isDisposed) != 0)
            return;

        try
        {
            waveOut.Stop();
        }
        catch
        {
            // ignored
        }
    }

    public Task PlayAsync
    (
        int               volume            = 100,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();
        SetVolume(volume);
        return PlayInternalAsync(cancellationToken);
    }

    private void SetVolume
    (
        int volume
    )
    {
        var normalizedVolume = Math.Clamp(volume, 0, 100) / 100f;
        audioFile.Volume = normalizedVolume;
    }

    private async Task PlayInternalAsync
    (
        CancellationToken cancellationToken
    )
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            waveOut.Init(audioFile);
            cancellationToken.ThrowIfCancellationRequested();
            waveOut.Play();

            await playbackStopped.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        finally
        {
            Stop();
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref isDisposed) != 0, typeof(AudioPlayer));
}
