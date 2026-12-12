using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

internal static class InventoryPipeChecks
{
    private const string Protocol = "SailingEra.Inventory.Read/1";
    private const int ItemTid = 42003;

    internal static async Task Run()
    {
        Guid instance = Guid.NewGuid(), session = Guid.NewGuid();
        string Reply(int count = 2, Guid? sessionId = null, int item = ItemTid,
            string build = Game.Supported, string protocol = Protocol) => JsonSerializer.Serialize(new
        {
            Protocol = protocol, Build = build, InstanceId = instance, HeroId = 153, PortId = 175,
            Bag = new
            {
                Target = new { SessionId = sessionId ?? session, ContainerId = "背包", ItemTid = item },
                Count = count, Room = 5, VisibleCount = count
            }
        });

        string valid = Reply();
        string atLimit = valid + new string(' ', 4096 - Encoding.UTF8.GetByteCount(valid));
        await Expect<InvalidDataException>("同槽重讀", Reply(sessionId: Guid.NewGuid()),
            (atLimit, 2), (Reply(3), 3));
        await Expect<InvalidDataException>("版本不符", Reply(build: "0"));
        await Expect<InvalidDataException>("協定不符", Reply(protocol: "SailingEra.Inventory.Read/2"));
        await Expect<InvalidDataException>("物品不符", Reply(item: 42001));
        await Expect<InvalidDataException>("空白當局", Reply(sessionId: Guid.Empty));
        await Expect<InvalidDataException>("負數庫存", valid.Replace("\"Count\":2", "\"Count\":-1"));
        await Expect<InvalidDataException>("庫存加容量溢位", Reply(int.MaxValue));
        await Expect<InvalidDataException>("缺少庫存", valid.Replace("\"Count\":2,", ""));
        await Expect<InvalidDataException>("缺少可加入件數", valid.Replace("\"Room\":5,", ""));
        await Expect<InvalidDataException>("缺少港口", valid.Replace("\"PortId\":175,", ""));
        await Expect<InvalidDataException>("JSON 損壞", valid[..^1]);
        await Expect<InvalidDataException>("超出訊息上限", atLimit + " ");
        await Expect<OperationCanceledException>("取消讀取");
        await Expect<IOException>("讀取時斷線");
        await Expect<TimeoutException>("連線後未回覆");
        Console.WriteLine("通過本機具名管道測試端的背包查詢、更新、換局及異常處理，未連接遊戲。");
    }

    private static async Task Expect<T>(string name, string? invalid = null,
        params (string Message, int Count)[] updates) where T : Exception
    {
        string pipe = "SailingEra.Tests." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
            PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 8192, 8192);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        await using var reader = InventoryPipe.WatchAsync(pipe, ItemTid, stop.Token).GetAsyncEnumerator();
        var buffer = new byte[4096];
        for (int i = 0; i <= updates.Length; i++)
        {
            var pending = reader.MoveNextAsync().AsTask();
            if (i == 0) await server.WaitForConnectionAsync(deadline.Token);
            int size = await server.ReadAsync(buffer, deadline.Token);
            if (size == 0)
            {
                await pending.WaitAsync(deadline.Token);
                throw new InvalidOperationException($"尚未發出查詢就斷線「{name}」。");
            }
            using var request = JsonDocument.Parse(buffer.AsMemory(0, size));
            var root = request.RootElement;
            if (!server.IsMessageComplete || root.GetProperty("Protocol").GetString() != Protocol ||
                root.GetProperty("Build").GetString() != Game.Supported || root.GetProperty("ItemTid").GetInt32() != ItemTid)
                throw new InvalidOperationException($"背包查詢請求不符，案例「{name}」第 {i + 1} 輪。");

            if (i < updates.Length)
            {
                await server.WriteAsync(Encoding.UTF8.GetBytes(updates[i].Message), deadline.Token);
                if (!await pending.WaitAsync(deadline.Token) || reader.Current.Bag.Count != updates[i].Count)
                    throw new InvalidOperationException($"背包第 {i + 1} 次讀取未取得預期件數。");
                continue;
            }

            // 最後一輪故意回傳異常資料、取消、斷線，或維持連線等候客戶端自行逾時。
            if (invalid != null) await server.WriteAsync(Encoding.UTF8.GetBytes(invalid), deadline.Token);
            else if (typeof(T) == typeof(OperationCanceledException)) stop.Cancel();
            else if (typeof(T) == typeof(IOException)) server.Disconnect();
            try { await pending.WaitAsync(deadline.Token); }
            catch (T) when (!deadline.IsCancellationRequested) { return; }
            throw new InvalidOperationException($"背包通訊未攔截「{name}」，預期 {typeof(T).Name}。");
        }
    }
}
