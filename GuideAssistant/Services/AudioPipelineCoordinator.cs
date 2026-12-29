using System;
using System.Collections.Generic;
using System.Threading;

namespace GuideAssistant.Services;

public sealed record AudioFormatSpec(int SampleRate, int Channels, int BitsPerSample, bool IsFloat);

public sealed record AudioPipelineStats(
    long FramesSubmitted,
    long FramesEnqueued,
    long FramesDropped,
    long FormatTransitions,
    long GenerationRestarts,
    bool IsPaused,
    int QueuedFrames,
    int Generation);

public sealed class AudioPipelineCoordinator : IDisposable
{
    private readonly object _gate = new();
    private readonly int _targetSampleRate;
    private readonly int _maxQueuedFrames;
    private readonly Queue<byte[]> _queuedFrames = new();
    private AudioFormatSpec? _currentFormat;
    private AudioPcmResampler? _resampler;
    private CancellationTokenSource? _generationSource = new();
    private bool _isPaused;
    private int _generation;
    private long _framesSubmitted;
    private long _framesEnqueued;
    private long _framesDropped;
    private long _formatTransitions;
    private long _generationRestarts;

    public AudioPipelineCoordinator(int targetSampleRate = 16000, int maxQueuedFrames = 64)
    {
        if (targetSampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(targetSampleRate));
        if (maxQueuedFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maxQueuedFrames));

        _targetSampleRate = targetSampleRate;
        _maxQueuedFrames = maxQueuedFrames;
    }

    public AudioFormatSpec? CurrentFormat
    {
        get { lock (_gate) return _currentFormat; }
    }

    public bool IsPaused
    {
        get { lock (_gate) return _isPaused; }
    }

    public int CurrentGeneration
    {
        get { lock (_gate) return _generation; }
    }

    public CancellationToken CurrentToken
    {
        get { lock (_gate) return _generationSource?.Token ?? new CancellationToken(canceled: true); }
    }

    public void ConfigureFormat(AudioFormatSpec format)
    {
        ArgumentNullException.ThrowIfNull(format);
        lock (_gate)
        {
            if (_generationSource is null || _currentFormat == format) return;

            _resampler = new AudioPcmResampler(
                format.SampleRate, format.Channels, format.BitsPerSample, format.IsFloat, _targetSampleRate);
            _currentFormat = format;
            _formatTransitions++;
            _queuedFrames.Clear();
        }
    }

    public void SetPlaybackState(bool isPaused)
    {
        lock (_gate)
        {
            if (_generationSource is null) return;

            _isPaused = isPaused;
            if (isPaused) _queuedFrames.Clear();
        }
    }

    public CancellationToken BeginGeneration()
    {
        CancellationTokenSource previous;
        CancellationToken token;
        lock (_gate)
        {
            if (_generationSource is null) return new CancellationToken(canceled: true);

            previous = _generationSource;
            _generationSource = new CancellationTokenSource();
            token = _generationSource.Token;
            _generation++;
            _generationRestarts++;
            _queuedFrames.Clear();
        }

        // Cancellation callbacks can call back into the coordinator.
        CancelAndDispose(previous);
        return token;
    }

    public void CancelCurrentGeneration() => BeginGeneration();

    public bool SubmitRawAudio(byte[] buffer, int length, out byte[]? resampledPcm)
    {
        lock (_gate)
        {
            _framesSubmitted++;
            resampledPcm = null;
            if (_generationSource is null || _isPaused || _resampler is null) return false;

            var pcm = _resampler.Convert(buffer, length);
            if (pcm.Length == 0) return false;

            if (_queuedFrames.Count == _maxQueuedFrames)
            {
                _queuedFrames.Dequeue();
                _framesDropped++;
            }

            _queuedFrames.Enqueue(pcm);
            _framesEnqueued++;
            resampledPcm = pcm;
            return true;
        }
    }

    public bool TryDequeueResampled(out byte[] pcm)
    {
        lock (_gate)
        {
            if (_queuedFrames.TryDequeue(out var frame))
            {
                pcm = frame;
                return true;
            }

            pcm = Array.Empty<byte>();
            return false;
        }
    }

    public void OnSeek() => BeginGeneration();

    public AudioPipelineStats GetStats()
    {
        lock (_gate)
        {
            return new AudioPipelineStats(_framesSubmitted, _framesEnqueued, _framesDropped,
                _formatTransitions, _generationRestarts, _isPaused, _queuedFrames.Count, _generation);
        }
    }

    public void Dispose()
    {
        CancellationTokenSource previous;
        lock (_gate)
        {
            if (_generationSource is null) return;

            previous = _generationSource;
            _generationSource = null;
            _queuedFrames.Clear();
        }

        CancelAndDispose(previous);
    }

    private static void CancelAndDispose(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        finally
        {
            source.Dispose();
        }
    }
}
