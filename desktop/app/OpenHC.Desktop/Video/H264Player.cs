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
/// 手机发的是实时流：时间轴按**到达时间**排，不跟手机 PTS 走。按 PTS 排时，只要网络/编码有一点积压，
/// 播放器就会把积压当成“未来时间”等着，画面就变成几秒才动一次。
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
    private DispatcherTimer? _statsTimer;
    private bool _disposed;
    private int _fps = 30;
    private int _configuredWidth;
    private int _configuredHeight;
    private long _durationTicks;
    private long _lastTimestamp = -1;
    private int _naturalWidth;
    private int _naturalHeight;
    private long _samplesDelivered;
    private long _samplesEnqueued;
    private long _keyFramesEnqueued;
    private long _lastStatsEnqueued;
    private long _lastStatsDelivered;
    private long _lastStatsKeyFrames;
    private long _lastStatsTick;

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

            _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _statsTimer.Tick += (_, _) => LogStats();
            _statsTimer.Start();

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
            _queue.Enqueue(new Frame(data, keyFrame));
            _samplesEnqueued++;
            if (keyFrame) _keyFramesEnqueued++;
            // 实时投屏最多留约 2 秒；再多就丢到最近关键帧。
            if (_queue.Count > Math.Max(90, _fps * 2)) DropBeforeNewestKeyFrame();
            PumpLocked();
        }
    }

    /// <summary>
    /// 样本时间戳直接对齐播放器当前播放位置（再加一点提前量），不跟手机 PTS、也不跟电脑墙钟。
    /// 手机暂停/恢复后播放器的时钟会停一下；按墙钟排会让新帧跑到“未来”，播放器就一直缓冲。
    /// </summary>
    private long DeliveryTimestamp()
    {
        long positionTicks;
        try
        {
            positionTicks = _player?.PlaybackSession.Position.Ticks ?? -1;
        }
        catch
        {
            positionTicks = -1;
        }

        var timestamp = positionTicks >= 0
            ? positionTicks + TimeSpan.TicksPerMillisecond * 40
            : _lastTimestamp + _durationTicks;
        if (timestamp <= _lastTimestamp) timestamp = _lastTimestamp + 1;
        _lastTimestamp = timestamp;
        return timestamp;
    }

    private void DropBeforeNewestKeyFrame()
    {
        var frames = _queue.ToArray();
        var lastKey = Array.FindLastIndex(frames, f => f.KeyFrame);
        if (lastKey < 0)
        {
            _queue.Clear();
            _log("视频积压，队列里没有关键帧，清空等待下一个关键帧");
            return;
        }

        // 只保留最新关键帧，其余丢掉；时间戳在交给播放器时按播放位置算。
        _queue.Clear();
        _queue.Enqueue(frames[lastKey]);
        _log("视频积压，丢到最近关键帧（保留 1 帧）");
    }

    private void LogStats()
    {
        if (_disposed) return;
        long enqueued;
        long delivered;
        int queue;
        long keyFrames;
        lock (_gate)
        {
            enqueued = _samplesEnqueued;
            delivered = _samplesDelivered;
            keyFrames = _keyFramesEnqueued;
            queue = _queue.Count;
        }

        var now = Environment.TickCount64;
        if (_lastStatsTick == 0)
        {
            _lastStatsTick = now;
            _lastStatsEnqueued = enqueued;
            _lastStatsDelivered = delivered;
            _lastStatsKeyFrames = keyFrames;
            return;
        }

        var seconds = (now - _lastStatsTick) / 1000.0;
        if (seconds <= 0) return;
        var inRate = (enqueued - _lastStatsEnqueued) / seconds;
        var outRate = (delivered - _lastStatsDelivered) / seconds;
        var keyRate = (keyFrames - _lastStatsKeyFrames) / seconds;
        _lastStatsTick = now;
        _lastStatsEnqueued = enqueued;
        _lastStatsDelivered = delivered;
        _lastStatsKeyFrames = keyFrames;

        var position = _player?.PlaybackSession.Position.TotalMilliseconds ?? -1;
        var state = _player?.PlaybackSession.PlaybackState;
        _log($"视频统计：到达 {inRate:F1}/s（关键帧 {keyRate:F1}/s），解码 {outRate:F1}/s，队列 {queue}，位置 {position:F0}ms，{state}");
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
            var sample = MediaStreamSample.CreateFromBuffer(buffer, TimeSpan.FromTicks(DeliveryTimestamp()));
            sample.Duration = TimeSpan.FromTicks(_durationTicks);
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

    private MediaPlayer? DisposePipeline(bool disposePlayer = true, bool pausePlayer = true)
    {
        _sizeTimer?.Stop();
        _sizeTimer = null;
        _statsTimer?.Stop();
        _statsTimer = null;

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
            _lastTimestamp = -1;
            _naturalWidth = 0;
            _naturalHeight = 0;
            _samplesDelivered = 0;
            _samplesEnqueued = 0;
            _keyFramesEnqueued = 0;
            _lastStatsEnqueued = 0;
            _lastStatsDelivered = 0;
            _lastStatsKeyFrames = 0;
            _lastStatsTick = 0;
        }

        try { _element.SetMediaPlayer(null); } catch { }
        var player = _player;
        _player = null;
        if (player != null)
        {
            try { player.MediaOpened -= OnMediaOpened; } catch { }
            try { player.MediaFailed -= OnMediaFailed; } catch { }
            if (pausePlayer)
            {
                try { player.Pause(); } catch { }
            }
            if (disposePlayer)
            {
                try { player.Dispose(); } catch { }
            }
        }
        if (_source != null)
        {
            try { _source.SampleRequested -= OnSampleRequested; } catch { }
            _source = null;
        }
        return disposePlayer ? null : player;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposePipeline();
    }

    /// <summary>
    /// 关窗口时用：拆管线和解除 MediaPlayerElement 的绑定留在 UI 线程，
    /// 耗时的 MediaPlayer.Dispose 放到后台，避免窗口关闭前卡住。
    /// </summary>
    public void DisposeDeferred()
    {
        if (_disposed) return;
        _disposed = true;
        var player = DisposePipeline(disposePlayer: false, pausePlayer: false);
        if (player == null) return;
        _ = Task.Run(() =>
        {
            try { player.Dispose(); } catch { }
        });
    }

    private readonly record struct Frame(byte[] Data, bool KeyFrame);

    private readonly record struct PendingRequest(
        MediaStreamSourceSampleRequest Request,
        MediaStreamSourceSampleRequestDeferral Deferral);
}
