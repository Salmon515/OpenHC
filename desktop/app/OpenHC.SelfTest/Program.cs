using System.Net;
using System.Net.Sockets;
using OpenHC.Core;

internal static class Program
{
    private static int Main(string[] args)
    {
        var identityPath = GetArg(args, "--identity") ?? FindRepoFile(Path.Combine("docs", "identity.example.json"));
        if (identityPath == null || !File.Exists(identityPath))
        {
            Console.Error.WriteLine("找不到身份资产文件。用 --identity <openhc-identity.json> 指定。");
            return 1;
        }

        var trustPath = GetArg(args, "--trust")
            ?? Path.Combine(Path.GetTempPath(), "openhc-selftest-" + Guid.NewGuid().ToString("N") + ".bin");
        var runSession = !args.Contains("--no-session");

        try
        {
            var json = File.ReadAllText(identityPath);
            var port = FindFreePort();
            var host = new SessionHost(new SessionOptions
            {
                IdentityJson = json,
                ControlPort = port,
                TrustFile = trustPath,
                Touch = true,
            });

            Console.WriteLine($"身份：{host.IdentitySummary}");
            Console.WriteLine($"deviceId：{host.DeviceId}");
            Console.WriteLine($"carInfo：{host.CarInfo.Length} 字节（应为 91）");
            Console.WriteLine($"信任库：{trustPath}（已配对 {host.PeerCount} 台）");

            if (host.CarInfo.Length != 91)
            {
                Console.Error.WriteLine($"FAIL：carInfo 长度 {host.CarInfo.Length}，应为 91");
                return 1;
            }
            if (host.DeviceId.Length != 64)
            {
                Console.Error.WriteLine($"FAIL：deviceId 长度 {host.DeviceId.Length}，应为 64");
                return 1;
            }

            CryptoCheck();

            if (!runSession)
            {
                Console.WriteLine("CARINFO OK（--no-session，不启动会话）");
                return 0;
            }

            using var listening = new ManualResetEventSlim(false);
            var actualPort = 0;
            host.Log += message => Console.WriteLine("[log] " + message);
            host.ControlListening += p =>
            {
                actualPort = p;
                listening.Set();
            };
            host.Ended += reason => Console.WriteLine("[ended] " + reason);

            host.Start();
            if (!listening.Wait(TimeSpan.FromSeconds(10)))
            {
                Console.Error.WriteLine("FAIL：10 秒内没有收到 ControlListening");
                return 2;
            }

            Console.WriteLine($"控制监听已就绪：0.0.0.0:{actualPort}（期望 {port}）");
            host.Stop();
            host.Close();
            Console.WriteLine("SELFTEST OK");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("FAIL：" + e);
            return 1;
        }
        finally
        {
            if (GetArg(args, "--trust") == null)
            {
                try { File.Delete(trustPath); } catch { }
            }
        }
    }

    /// <summary>开发自检：在 IKVM 运行时里跑一遍认证用的密码原语。</summary>
    private static void CryptoCheck()
    {
        Console.WriteLine("CRYPTO OK：" + SessionHost.CryptoSelfCheck());
    }

    private static string? GetArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(name.Length + 1)..];
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1];
        }
        return null;
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string? FindRepoFile(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, relative);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
