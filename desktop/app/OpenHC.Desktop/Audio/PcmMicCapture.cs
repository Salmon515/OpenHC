using NAudio.Wave;

namespace OpenHC.Desktop.Audio;

/// <summary>把默认麦克风采成 16 位 PCM，按手机这次协商的采样率/声道交给会话。</summary>
internal sealed class PcmMicCapture : IDisposable
{
    private readonly Action<byte[]> _send;
    private readonly Action<string> _log;
    private WaveInEvent? _input;
    private bool _disposed;

    public PcmMicCapture(Action<byte[]> send, Action<string> log)
    {
        _send = send;
        _log = log;
    }

    public void Start(int sampleRate, int channels)
    {
        Stop();
        if (_disposed || sampleRate <= 0 || channels <= 0) return;
        try
        {
            var input = new WaveInEvent
            {
                WaveFormat = new WaveFormat(sampleRate, 16, channels),
                BufferMilliseconds = 40,
                NumberOfBuffers = 3,
            };
            input.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                var data = new byte[e.BytesRecorded];
                Buffer.BlockCopy(e.Buffer, 0, data, 0, data.Length);
                try { _send(data); }
                catch (Exception ex) { _log("麦克风发送失败：" + ex.Message); }
            };
            input.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) _log("麦克风停止：" + e.Exception.Message);
            };
            input.StartRecording();
            _input = input;
            _log($"麦克风采集：{sampleRate} Hz / {channels} 声道 / 16 位 PCM");
        }
        catch (Exception e)
        {
            _log("启动麦克风失败：" + e.Message);
        }
    }

    public void Stop()
    {
        var input = _input;
        _input = null;
        if (input == null) return;
        try { input.StopRecording(); } catch { }
        try { input.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
