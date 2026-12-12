using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace SailingEra;

internal static class InventoryServerChecks
{
    internal static async Task Run()
    {
        string name = $"SailingEra.ServerTests.{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token = stop.Token;
        var session = Guid.NewGuid();
        var requests = new InventoryRequests();
        var mainThread = Environment.CurrentManagedThreadId;
        int calls = 0;
        InventoryReading? Read(int item)
        {
            if (Environment.CurrentManagedThreadId != mainThread)
                throw new InvalidOperationException("遊戲資料須在主執行緒讀取。");
            int call = Interlocked.Increment(ref calls);
            return item == 42003
                ? new InventoryReading(session, 153, 175, "背包", call, call == 1 ? null : 0)
                : null;
        }
        if (await requests.ReadAsync(int.MaxValue, token) != null)
            throw new InvalidOperationException("清單外的物品不可送交遊戲。");
        using (var cancelled = new CancellationTokenSource())
        {
            var queued = requests.ReadAsync(42003, cancelled.Token);
            cancelled.Cancel();
            try
            {
                await queued.WaitAsync(token);
                throw new InvalidOperationException("取消後的讀取不應回傳資料。");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            requests.Update(Read);
            if (calls != 0) throw new InvalidOperationException("取消後仍讀取遊戲。");
        }
        var frames = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        frames.Tick += (_, _) => requests.Update(Read);
        var firstQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<InventoryReading?> Queue(int item, CancellationToken cancel)
        {
            var task = requests.ReadAsync(item, cancel);
            if (!firstQueued.TrySetResult()) nextQueued.TrySetResult();
            return task;
        }
        var server = InventoryServer.RunAsync(name, Queue, Console.WriteLine, token);
        try
        {
            const string valid = "{\"Protocol\":\"SailingEra.Inventory.Read/1\",\"Build\":\"12609440\",\"ItemTid\":42003}";
            foreach (var invalid in new[] { "{", valid.Replace("Read", "Write"), valid.Replace("12609440", "0"),
                valid.Replace("42003", "-1"), valid[..^1] + ",\"Count\":3}", valid[..^1] + ",\"ItemTid\":42003}",
                valid.PadRight(4097), "" })
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(1500, token);
                if (invalid.Length != 0) await pipe.WriteAsync(Encoding.UTF8.GetBytes(invalid), token);
                if (await pipe.ReadAsync(new byte[1], token) != 0)
                    throw new InvalidOperationException("收到錯誤請求或閒置連線時不可回傳背包資料。");
            }
            if (firstQueued.Task.IsCompleted) throw new InvalidOperationException("錯誤請求觸發了遊戲讀取。");

            // 模擬遊戲主執行緒暫停。舊查詢尚未收到回應，玩家就停止並立刻重新查詢。
            using (var prior = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await prior.ConnectAsync(1500, token);
                await prior.WriteAsync(Encoding.UTF8.GetBytes(valid), token);
                await firstQueued.Task.WaitAsync(token);
            }

            Guid instance;
            await using (var reader = InventoryPipe.WatchAsync(name, 42003, token).GetAsyncEnumerator())
            {
                var reading = reader.MoveNextAsync().AsTask();
                await Task.WhenAny(reading, nextQueued.Task).WaitAsync(token);
                frames.Start();
                if (!await reading || reader.Current.Bag.Count != 1 ||
                    reader.Current.Bag.Room != null || reader.Current.Bag.VisibleCount != null ||
                    reader.Current.Bag.Target != new ItemTarget(session, "背包", 42003) ||
                    reader.Current.HeroId != 153 || reader.Current.PortId != 175)
                    throw new InvalidOperationException("當局背包讀取或未知容量回報錯誤。");
                instance = reader.Current.InstanceId;
                if (!await reader.MoveNextAsync() || reader.Current.Bag.Count != 2 || reader.Current.Bag.Room != 0)
                    throw new InvalidOperationException("同一連線未讀到庫存變化或滿載狀態。");
            }
            await using (var missing = InventoryPipe.WatchAsync(name, 42001, token).GetAsyncEnumerator())
            {
                try
                {
                    await missing.MoveNextAsync();
                    throw new InvalidOperationException("缺少當局資料仍回傳背包。");
                }
                catch (InvalidDataException ex) when (ex.Message.Contains("尚未取得背包")) { }
            }
            await using var again = InventoryPipe.WatchAsync(name, 42003, token).GetAsyncEnumerator();
            if (!await again.MoveNextAsync() || again.Current.InstanceId != instance || again.Current.Bag.Count != 4)
                throw new InvalidOperationException("重連未取得同一執行個體的最新資料。");
        }
        finally
        {
            frames.Stop();
            stop.Cancel();
            await server.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Console.WriteLine("通過背包伺服端與桌面端管道整合測試，讀值來自測試回呼。");
    }
}
