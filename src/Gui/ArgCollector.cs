using System.IO;
using System.IO.Pipes;
using System.Text;

namespace VeriArc.Gui;

/// <summary>
/// 右クリックメニューで複数の項目を選ぶと、エクスプローラーは項目ごとに VeriArc を起動する。
/// 同じ操作 (例: 「ZIP に圧縮」) で起動された最初のプロセスが少しの間パスを受け付け、
/// 後から起動したプロセスはパスを渡してすぐ終了する。これで 1 つのアーカイブ・1 つのウィンドウにまとまる。
/// </summary>
internal static class ArgCollector
{
    /// <summary>
    /// 自分が代表になった場合は集めたパスの一覧を返す。他のプロセスに渡した場合は null (すぐ終了してよい)。
    /// </summary>
    public static List<string>? Collect(string verb, IReadOnlyList<string> myPaths, int quietMs = 400, int maxMs = 4000)
    {
        string id = $"VeriArc.{verb}.{Environment.UserName}";
        var deadline = Environment.TickCount64 + 3000;
        while (true)
        {
            using var mutex = new Mutex(true, @"Local\" + id, out bool created);
            if (created)
            {
                try { return Listen(id, myPaths, quietMs, maxMs); }
                finally { mutex.ReleaseMutex(); }
            }
            if (TrySend(id, myPaths)) return null;
            if (Environment.TickCount64 > deadline) return myPaths.ToList();   // 代表が応答しない → 自分で処理
            Thread.Sleep(50);
        }
    }

    private static List<string> Listen(string id, IReadOnlyList<string> myPaths, int quietMs, int maxMs)
    {
        var all = new List<string>(myPaths);
        long start = Environment.TickCount64, last = start;
        while (true)
        {
            long now = Environment.TickCount64;
            long remain = Math.Min(last + quietMs, start + maxMs) - now;
            if (remain <= 0) break;
            using var server = new NamedPipeServerStream(id, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                                                         PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource((int)remain);
            try
            {
                server.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
                using var ms = new MemoryStream();
                server.CopyTo(ms);
                all.AddRange(Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                last = Environment.TickCount64;
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { }
        }
        return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool TrySend(string id, IReadOnlyList<string> paths)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", id, PipeDirection.Out);
            client.Connect(300);
            var data = Encoding.UTF8.GetBytes(string.Join("\n", paths));
            client.Write(data);
            client.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            return false;
        }
    }
}
