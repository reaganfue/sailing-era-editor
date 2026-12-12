using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

// 每次只查一種物品。每個請求與回覆各佔一個 Windows 管道訊息，以 UTF-8 JSON 傳輸。
internal static class InventoryPipe
{
    internal const string Name = "SailingEra.Inventory";
    internal const string Protocol = "SailingEra.Inventory.Read/1";
    internal sealed record Reply(string Protocol, string Build, Guid InstanceId, int HeroId,
        [property: JsonRequired] int PortId, BagView Bag);

    internal static async IAsyncEnumerable<Reply> WatchAsync(string name, int itemTid,
        [EnumeratorCancellation] CancellationToken stop)
    {
        if (itemTid <= 0) throw new ArgumentOutOfRangeException(nameof(itemTid));
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        // 舊客戶端離線時，遊戲端可能仍在等待主執行緒完成上一筆讀取（最多兩秒）。
        try { await pipe.ConnectAsync(3000, stop).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            throw new TimeoutException("連線逾時。讀取背包需要遊戲端連接模組，遊戲忙碌時請稍後重試。");
        }
        // Windows 用戶端預設以位元組讀取，直接要求訊息模式以保留每筆回覆的邊界。
        try { pipe.ReadMode = PipeTransmissionMode.Message; }
        catch (IOException ex) { throw new InvalidDataException("無法以訊息模式讀取背包，請確認連接模組。", ex); }
        byte[] query = JsonSerializer.SerializeToUtf8Bytes(new { Protocol, Build = Game.Supported, ItemTid = itemTid });
        var buffer = new byte[4096];
        Reply? first = null;
        while (true)
        {
            int length;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    await pipe.WriteAsync(query, deadline.Token).ConfigureAwait(false);
                    length = await pipe.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    throw new TimeoutException("背包讀取逾時，請確認遊戲狀態後重試。");
                }
            }
            if (length == 0) throw new EndOfStreamException();
            if (!pipe.IsMessageComplete) throw new InvalidDataException("背包回覆超過長度限制。");
            var reply = Parse(buffer.AsSpan(0, length), itemTid);
            first ??= reply;
            if (reply.InstanceId != first.InstanceId || reply.Bag.Target != first.Bag.Target ||
                reply.HeroId != first.HeroId || reply.PortId != first.PortId)
                throw new InvalidDataException("當局、角色、港口或容器已切換，請重新讀取。");
            stop.ThrowIfCancellationRequested();
            yield return reply;
            await Task.Delay(1000, stop).ConfigureAwait(false);
        }
    }

    private static Reply Parse(ReadOnlySpan<byte> bytes, int itemTid)
    {
        Reply? reply;
        try { reply = JsonSerializer.Deserialize<Reply>(bytes); }
        catch (JsonException ex) { throw new InvalidDataException("背包資料格式不符。", ex); }
        if (reply == null || reply.Protocol != Protocol || reply.Build != Game.Supported)
            throw new InvalidDataException("遊戲版本或連接模組協定不符。");
        if (reply.Bag == null) throw new InvalidDataException("尚未取得背包，請進入遊戲進度後重試。");
        var bag = reply.Bag;
        var target = bag.Target;
        if (reply.InstanceId == Guid.Empty || reply.HeroId <= 0 || reply.PortId < 0 ||
            target.SessionId == Guid.Empty || target.ItemTid != itemTid ||
            string.IsNullOrWhiteSpace(target.ContainerId) || target.ContainerId.Length > 64 ||
            target.ContainerId.Any(char.IsControl) || bag.Count < 0 || bag.Room < 0 ||
            bag.Room > int.MaxValue - bag.Count || bag.VisibleCount < 0)
            throw new InvalidDataException("無法核對當局、物品或背包數量，請重新讀取。");
        return reply;
    }
}
