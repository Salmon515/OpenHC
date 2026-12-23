using System.Diagnostics;

namespace OpenHC.Desktop.Video;

/// <summary>
/// 演示模式：读一段本地 H.264 Annex-B 文件，按帧率喂给 H264Player。
/// 用来在没有手机的情况下检查解码、显示比例、全屏和触摸换算。
/// </summary>
internal static class DemoFeeder
{
    public sealed record AccessUnit(byte[] Data, bool KeyFrame);

    public static async Task PlayAsync(string path, H264Player player, int fps, CancellationToken token)
    {
        var data = await File.ReadAllBytesAsync(path, token);
        var units = Parse(data);
        if (units.Count == 0) throw new InvalidDataException("演示视频里没有解析到 H.264 帧");

        var frameUs = 1_000_000L / Math.Max(1, fps);
        while (!token.IsCancellationRequested)
        {
            var clock = Stopwatch.StartNew();
            for (var i = 0; i < units.Count; i++)
            {
                if (token.IsCancellationRequested) return;
                player.Enqueue(units[i].Data, i * frameUs, units[i].KeyFrame);
                var dueMs = (i + 1) * 1000.0 / fps;
                var delay = dueMs - clock.Elapsed.TotalMilliseconds;
                if (delay > 0.5) await Task.Delay(TimeSpan.FromMilliseconds(delay), token);
            }
        }
    }

    /// <summary>按 Annex-B 起始码切 NAL，再按 AUD / 首个 slice 合成访问单元。</summary>
    public static List<AccessUnit> Parse(byte[] data)
    {
        var nals = new List<(int Type, byte[] Data)>();
        var position = 0;
        while (position < data.Length)
        {
            var start = FindStartCode(data, position, out var startLength);
            if (start < 0) break;
            var nalStart = start + startLength;
            var next = FindStartCode(data, nalStart, out _);
            var end = next < 0 ? data.Length : next;
            if (end > nalStart)
            {
                var nal = data[nalStart..end];
                var type = nal[0] & 0x1F;
                if (type != 0) nals.Add((type, nal));
            }
            position = end < data.Length ? end : data.Length;
        }

        var units = new List<AccessUnit>();
        using var current = new MemoryStream();
        var hasVcl = false;
        var keyFrame = false;

        void Flush()
        {
            if (current.Length == 0) return;
            units.Add(new AccessUnit(current.ToArray(), keyFrame));
            current.SetLength(0);
            hasVcl = false;
            keyFrame = false;
        }

        foreach (var (type, nal) in nals)
        {
            var vcl = type is >= 1 and <= 5;
            var startsNew = type == 9 || (vcl && hasVcl && FirstMbIsZero(nal));
            if (startsNew) Flush();

            AppendStartCode(current);
            current.Write(nal, 0, nal.Length);
            if (vcl) hasVcl = true;
            if (type == 5) keyFrame = true;
        }
        Flush();
        return units;
    }

    private static bool FirstMbIsZero(byte[] nal)
    {
        // slice_header 的第一个字段 first_mb_in_slice 是 ue(v)：首 bit 为 1 表示 0。
        return nal.Length > 1 && (nal[1] & 0x80) != 0;
    }

    private static void AppendStartCode(Stream stream)
    {
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(1);
    }

    private static int FindStartCode(byte[] data, int from, out int length)
    {
        length = 0;
        for (var i = from; i + 3 <= data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0) continue;
            if (data[i + 2] == 1)
            {
                length = 3;
                return i;
            }
            if (i + 4 <= data.Length && data[i + 2] == 0 && data[i + 3] == 1)
            {
                length = 4;
                return i;
            }
        }
        return -1;
    }
}
