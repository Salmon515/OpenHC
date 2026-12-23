using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Security.Cryptography;

namespace OpenHC.Desktop.Video;

/// <summary>
/// 把协议层交出来的 H.264 Annex-B 帧喂给 Windows Media Foundation（MediaStreamSource + MediaPlayer），
/// 由系统硬解并在 MediaPlayerElement 里显示。
///
/// 手机发的是实时流：不按 PTS 做严格同步，时间戳只用于让解码器按顺序出帧；队列积压时丢到最近的关键帧为止。
/// </summary>
public sealed class H264Player : IDisposable
{
    private readonly MediaPlayerElement _element;
    private readonly DispatcherQueue _dispatcher;
    private readonly Action<string> _log;
    private readonly object _gate = new();

    private readonly Queue<Frame> _queue = new();
    private readonly List<PendingRequest> _pending = new();

    private MediaPlayer? _player;
    private MediaStreamSource? _source;
    private DispatcherTimer? _sizeTimer;
    private bool _disposed;
    private int _fps = 30;
    private int _configuredWidth;
    private int _configuredHeight;
    private long _durationTicks;
    private long _firstPtsUs = -1;
    private long _lastPtsUs = -1;
    private long _lastTimestamp = -1;
    private int _naturalWidth;
    private int _naturalHeight;
    private long _samplesDelivered;

    public event Action<int, int>? VideoSizeChanged;
    public event Action<string>? Failed;

    public H264Player(MediaPlayerElement element, DispatcherQueue dispatcher, Action<string> log)
    {
        _element = element;
        _dispatcher = dispatcher;
        _log = log;
    }

    public int NaturalVideoWidth
    {
        get
        {
            var session = _player?.PlaybackSession;
            return session != null && session.NaturalVideoWidth > 0 ? (int)session.NaturalVideoWidth : _naturalWidth;
        }
    }

    public int NaturalVideoHeight
    {
        get
        {
            var session = _player?.PlaybackSession;
            return session != null && session.NaturalVideoHeight > 0 ? (int)session.NaturalVideoHeight : _naturalHeight;
        }
    }

    public bool IsConfigured => _player != null;

    /// <summary>按协商参数建好解码管线。重复调用同一个尺寸会忽略。</summary>
    public void Configure(int width, int height, int fps)
    {
        if (_disposed) return;
        if (width <= 0 || height <= 0) return;
        if (_player != null && width == _configuredWidth && height == _configuredHeight && fps == _fps) return;

        DisposePipeline();
        _configuredWidth = width;
        _configuredHeight = height;
        _fps = fps is > 0 and <= 240 ? fps : 30;
        _durationTicks = Math.Max(1, TimeSpan.TicksPerSecond / _fps);

        try
        {
            var properties = VideoEncodingProperties.CreateH264();
            properties.Width = (uint)width;
            properties.Height = (uint)height;
            var descriptor = new VideoStreamDescriptor(properties) { Label = "OpenHC 投屏" };

            _source = new MediaStreamSource(descriptor);
            try
            {
                // 实时流不预缓冲；有些系统版本不接受 0，退到 100ms。
                _source.BufferTime = TimeSpan.Zero;
            }
            catch
            {
                _source.BufferTime = TimeSpan.FromMilliseconds(100);
            }
            _source.SampleRequested += OnSampleRequested;

            _player = new MediaPlayer
            {
                RealTimePlayback = true,
                AutoPlay = true,
            };
            _player.MediaOpened += OnMediaOpened;
            _player.MediaFailed += OnMediaFailed;
            _player.Source = MediaSource.CreateFromMediaStreamSource(_source);
            _element.SetMediaPlayer(_player);
            _player.Play();

            _sizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _sizeTimer.Tick += (_, _) => PollNaturalSize();
            _sizeTimer.Start();

            _log($"视频管线已配置：{width}x{height}@{_fps}");
        }
        catch (Exception e)
        {
            _log($"创建视频管线失败：{e.GetType().Name}: {e.Message}");
            Failed?.Invoke($"创建视频管线失败：{e.Message}");
        }
    }

    /// <summary>协议线程调用。data 已经是副本，可以直接排队。</summary>
    public void Enqueue(byte[] data, long ptsMicros, bool keyFrame)
    {
        if (_disposed || data.Length == 0) return;

        lock (_gate)
        {
            var timestamp = NextTimestamp(ptsMicros);
            _queue.Enqueue(new Frame(data, timestamp, _durationTicks, keyFrame));
            if (_queue.Count > 150) DropBeforeNewestKeyFrame();
            PumpLocked();
        }
    }

    private long NextTimestamp(long ptsUs)
    {
        if (_lastTimestamp < 0)
        {
            _lastTimestamp = 0;
            _lastPtsUs = ptsUs;
            _firstPtsUs = ptsUs;
            return 0;
        }
        if (_firstPtsUs < 0) _firstPtsUs = ptsUs;

        if (ptsUs > 0 && ptsUs >= _firstPtsUs)
        {
            var candidate = (ptsUs - _firstPtsUs) * 10; // 1us = 10 * 100ns
            if (candidate > _lastTimestamp && candidate - _lastTimestamp < TimeSpan.TicksPerSecond * 5)
            {
                _lastTimestamp = candidate;
                _lastPtsUs = ptsUs;
                return candidate;
            }
        }

        // PTS 缺失、重复或大跳变：按帧率推一个连续时间轴。
        _lastTimestamp += _durationTicks;
        _lastPtsUs = ptsUs;
        return _lastTimestamp;
    }

    private void DropBeforeNewestKeyFrame()
    {
        var frames = _queue.ToArray();
        var lastKey = Array.FindLastIndex(frames, f => f.KeyFrame);
        if (lastKey <= 0) return;
        _queue.Clear();
        for (var i = lastKey; i < frames.Length; i++) _queue.Enqueue(frames[i]);
        _log($"视频积压，丢弃到最近关键帧（保留 {_queue.Count} 帧）");
    }

    private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        var request = args.Request;
        if (_disposed)
        {
            request.Sample = null;
            return;
        }

        MediaStreamSourceSampleRequestDeferral? deferral;
        try
        {
            deferral = request.GetDeferral();
        }
        catch
        {
            return;
        }

        lock (_gate)
        {
            if (_queue.Count > 0)
            {
                var frame = _queue.Dequeue();
                Complete(request, deferral, frame);
            }
            else
            {
                _pending.Add(new PendingRequest(request, deferral));
            }
        }
    }

    private void PumpLocked()
    {
        while (_pending.Count > 0 && _queue.Count > 0)
        {
            var pending = _pending[0];
            _pending.RemoveAt(0);
            var frame = _queue.Dequeue();
            Complete(pending.Request, pending.Deferral, frame);
        }
    }

    private void Complete(MediaStreamSourceSampleRequest request, MediaStreamSourceSampleRequestDeferral deferral, Frame frame)
    {
        try
        {
            var buffer = CryptographicBuffer.CreateFromByteArray(frame.Data);
            var sample = MediaStreamSample.CreateFromBuffer(buffer, TimeSpan.FromTicks(frame.Timestamp));
            sample.Duration = TimeSpan.FromTicks(frame.Duration);
            sample.KeyFrame = frame.KeyFrame;
            request.Sample = sample;
            _samplesDelivered++;
            if (_samplesDelivered == 1)
                _log("已送出第一帧视频样本");
            else if (_samplesDelivered % 120 == 0)
                _log($"已送出 {_samplesDelivered} 帧视频样本");
        }
        catch (Exception e)
        {
            _log($"送视频样本失败：{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            try { deferral.Complete(); } catch { }
        }
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        _log("视频解码器已打开");
        PollNaturalSize();
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        var message = $"视频解码失败：{args.Error} {args.ErrorMessage}";
        _log(message);
        Failed?.Invoke(message);
    }

    private void PollNaturalSize()
    {
        if (_disposed) return;
        var session = _player?.PlaybackSession;
        if (session == null) return;
        var width = (int)session.NaturalVideoWidth;
        var height = (int)session.NaturalVideoHeight;
        if (width <= 0 || height <= 0) return;
        if (width == _naturalWidth && height == _naturalHeight) return;
        _naturalWidth = width;
        _naturalHeight = height;
        _log($"解码输出尺寸：{width}x{height}");
        _dispatcher.TryEnqueue(() => VideoSizeChanged?.Invoke(width, height));
    }

    private void DisposePipeline()
    {
        _sizeTimer?.Stop();
        _sizeTimer = null;

        lock (_gate)
        {
            _queue.Clear();
            foreach (var pending in _pending)
            {
                try
                {
                    pending.Request.Sample = null;
                    pending.Deferral.Complete();
                }
                catch { }
            }
            _pending.Clear();
            _firstPtsUs = -1;
            _lastPtsUs = -1;
            _lastTimestamp = -1;
            _naturalWidth = 0;
            _naturalHeight = 0;
            _samplesDelivered = 0;
        }

        try { _element.SetMediaPlayer(null); } catch { }
        if (_player != null)
        {
            try { _player.MediaOpened -= OnMediaOpened; } catch { }
            try { _player.MediaFailed -= OnMediaFailed; } catch { }
            try { _player.Pause(); } catch { }
            try { _player.Dispose(); } catch { }
            _player = null;
        }
        if (_source != null)
        {
            try { _source.SampleRequested -= OnSampleRequested; } catch { }
            _source = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposePipeline();
    }

    private readonly record struct Frame(byte[] Data, long Timestamp, long Duration, bool KeyFrame);

    private readonly record struct PendingRequest(
        MediaStreamSourceSampleRequest Request,
        MediaStreamSourceSampleRequestDeferral Deferral);
}
