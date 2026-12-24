using NAudio.Wave;

namespace OpenHC.Desktop.Audio;

/// <summary>把手机发来的 PCM 载荷放进系统声卡。采样率/声道变化时重建输出。</summary>
internal sealed class PcmAudioPlayer : IDisposable
{
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private WaveOutEvent? _output;
    private BufferedWaveProvider? _buffer;
    private WaveFormat? _format;
    private bool _disposed;
    private bool _unsupportedLogged;

    public PcmAudioPlayer(Action<string> log) => _log = log;

    public void Push(byte[] data, int sampleRate, int channels, int bitsPerSample, string codec, string byteOrder)
    {
        if (_disposed || data.Length == 0) return;
        if (!string.Equals(codec, "PCM", StringComparison.OrdinalIgnoreCase))
        {
            if (!_unsupportedLogged)
            {
                _unsupportedLogged = true;
                _log($"音频：手机发的是 {codec}，当前只支持 PCM");
            }
            return;
        }
        if (sampleRate <= 0 || channels <= 0 || bitsPerSample is not (8 or 16 or 24 or 32)) return;

        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                var format = new WaveFormat(sampleRate, bitsPerSample, channels);
                if (_format == null || _format.SampleRate != sampleRate ||
                    _format.Channels != channels || _format.BitsPerSample != bitsPerSample)
                {
                    Recreate(format);
                }
                if (_buffer == null) return;

                var payload = data;
                if (bitsPerSample == 16 && string.Equals(byteOrder, "BIG_ENDIAN", StringComparison.OrdinalIgnoreCase))
                {
                    payload = (byte[])data.Clone();
                    for (var i = 0; i + 1 < payload.Length; i += 2)
                        (payload[i], payload[i + 1]) = (payload[i + 1], payload[i]);
                }

                // 声音比画面晚一点没关系；缓冲太多会越来越延迟。
                if (_buffer.BufferedDuration > TimeSpan.FromMilliseconds(700)) _buffer.ClearBuffer();
                _buffer.AddSamples(payload, 0, payload.Length);
            }
            catch (Exception e)
            {
                _log("音频播放失败：" + e.Message);
            }
        }
    }

    private void Recreate(WaveFormat format)
    {
        try { _output?.Stop(); } catch { }
        try { _output?.Dispose(); } catch { }
        _format = format;
        _buffer = new BufferedWaveProvider(format)
        {
            BufferDuration = TimeSpan.FromMilliseconds(500),
            DiscardOnBufferOverflow = true,
        };
        _output = new WaveOutEvent { DesiredLatency = 120, NumberOfBuffers = 3 };
        _output.Init(_buffer);
        _output.Play();
        _log($"音频播放：{format.SampleRate} Hz / {format.Channels} 声道 / {format.BitsPerSample} 位 PCM");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _output?.Stop(); } catch { }
            try { _output?.Dispose(); } catch { }
            _output = null;
            _buffer = null;
        }
    }
}
