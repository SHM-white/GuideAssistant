using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace GuideAssistant.Services;

public sealed class AudioPcmResampler
{
    private readonly int _channels;
    private readonly int _sampleBytes;
    private readonly int _frameBytes;
    private readonly bool _isFloat;
    private readonly double _step;
    private double _nextPosition;

    public AudioPcmResampler(int sampleRate, int channels, int bitsPerSample, bool isFloat, int targetSampleRate = 16000)
    {
        if (sampleRate <= 0 || channels <= 0 || targetSampleRate <= 0 || bitsPerSample != (isFloat ? 32 : 16))
            throw new NotSupportedException("Audio resampling requires positive sample rates and channel count, and either float32 or PCM16 input.");

        _channels = channels;
        _sampleBytes = bitsPerSample / 8;
        _frameBytes = channels * _sampleBytes;
        _isFloat = isFloat;
        _step = (double)sampleRate / targetSampleRate;
    }

    public byte[] Convert(byte[] input, int length)
    {
        if (length <= 0) return Array.Empty<byte>();
        var frames = length / _frameBytes;
        if (frames == 0) return Array.Empty<byte>();

        if (!_isFloat && _channels == 1 && _step == 1)
            return input.AsSpan(0, frames * _frameBytes).ToArray();

        var mono = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            float sum = 0;
            for (int channel = 0; channel < _channels; channel++)
            {
                int offset = frame * _frameBytes + channel * _sampleBytes;
                var sampleBytes = input.AsSpan(offset);
                sum += _isFloat
                    ? BinaryPrimitives.ReadSingleLittleEndian(sampleBytes)
                    : BinaryPrimitives.ReadInt16LittleEndian(sampleBytes) / 32768f;
            }
            mono[frame] = sum / _channels;
        }

        var output = new List<byte>(frames * 2);
        while (_nextPosition < frames)
        {
            int index = (int)_nextPosition;
            double fraction = _nextPosition - index;
            float current = mono[index];
            float following = mono[Math.Min(index + 1, frames - 1)];
            float sample = Math.Clamp((float)(current + (following - current) * fraction), -1f, 1f);
            short pcm = (short)Math.Round(sample * (sample < 0 ? 32768f : 32767f));
            output.Add(unchecked((byte)pcm));
            output.Add(unchecked((byte)(pcm >> 8)));
            _nextPosition += _step;
        }
        _nextPosition -= frames;
        return output.ToArray();
    }
}
