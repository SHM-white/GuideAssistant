using NAudio.Wave;

namespace GuideAssistant.Services;

/// <summary>
/// Converts native WASAPI mix-format samples into the 16 kHz, 16-bit mono PCM
/// required by System.Speech. Maintains the resampling phase across callbacks.
/// </summary>
internal sealed class LoopbackPcmConverter
{
    private readonly AudioPcmResampler _resampler;

    internal LoopbackPcmConverter(WaveFormat format)
    {
        var encoding = format.Encoding;
        if (format is WaveFormatExtensible extensible)
        {
            var floatGuid = new Guid("00000003-0000-0010-8000-00aa00389b71");
            var pcmGuid = new Guid("00000001-0000-0010-8000-00aa00389b71");
            if (extensible.SubFormat == floatGuid) encoding = WaveFormatEncoding.IeeeFloat;
            else if (extensible.SubFormat == pcmGuid) encoding = WaveFormatEncoding.Pcm;
        }
        var floatingPoint = encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32;
        if (!floatingPoint && !(encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == 16))
            throw new NotSupportedException($"Unsupported loopback format: {format}");
        if (format.SampleRate <= 0 || format.Channels <= 0)
            throw new NotSupportedException($"Invalid loopback format: {format}");
        _resampler = new AudioPcmResampler(format.SampleRate, format.Channels, format.BitsPerSample, floatingPoint, 16000);
    }

    internal byte[] Convert(byte[] input, int length) => _resampler.Convert(input, length);
}
