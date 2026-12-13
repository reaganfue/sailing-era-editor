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
        [property: JsonRequired] int PortId, BagView Bag, Guid WriteSession = default);

    internal static async Task<GiveResult> GiveAsync(string name, Reply preview, GiveItem request, CancellationToken stop)
    {
        if (preview.Protocol != Protocol || preview.Build != Game.Supported || preview.InstanceId == Guid.Empty ||
            preview.WriteSession == Guid.Empty || preview.Bag.Target != request.Target ||
            request.Target.ContainerId != "背包" || !LiveInventory.Supports(request.Target.ItemTid) ||
            request.OperationId == Guid.Empty || request.Before != preview.Bag.Count ||
            request.Room != preview.Bag.Room || request.Quantity <= 0 || request.Quantity > request.Room ||
            request.Before < 0 || request.Room > int.MaxValue - request.Before ||
            (preview.Bag.VisibleCount is int shown && shown != request.Before))
            return new(GiveStatus.Rejected, "無法核對加入目標、原值或容量。");

        var command = new InventoryCommand(InventoryCommand.Version, Game.Supported, preview.InstanceId,
            preview.WriteSession, request.OperationId, request.Target.SessionId, preview.HeroId, preview.PortId,
            request.Target.ItemTid, request.Before, request.Room, request.Quantity, false);
        bool sent = false;
        async Task<GiveResult> Exchange(InventoryCommand value)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            using var pipe = new NamedPipeClientStream(".", name + ".Give", PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(2500, deadline.Token).ConfigureAwait(false);
            pipe.ReadMode = PipeTransmissionMode.Message;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            sent = true;
            await pipe.WriteAsync(bytes, deadline.Token).ConfigureAwait(false);
            var buffer = new byte[4096];
            int n = await pipe.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
            if (n == 0 || !pipe.IsMessageComplete) throw new InvalidDataException("未收到完整收據。");
            var receipt = JsonSerializer.Deserialize<InventoryReceipt>(buffer.AsSpan(0, n));
            if (receipt == null || receipt.Protocol != value.Protocol || receipt.Build != value.Build ||
                receipt.InstanceId != value.InstanceId || receipt.OperationId != value.OperationId ||
                receipt.Result is not { } result || !Enum.IsDefined(result.Status) ||
                string.IsNullOrWhiteSpace(result.Message) || result.Count < 0 ||
                (result.Status == GiveStatus.Verified && result.Count != request.Before + request.Quantity) ||
                (value.Lookup && !result.Replay && result.Status != GiveStatus.Unconfirmed))
                throw new InvalidDataException("無法核對遊戲端收據。");
            return result;
        }

        static bool Interrupted(Exception ex) => ex is IOException or TimeoutException or OperationCanceledException
            or UnauthorizedAccessException or InvalidDataException or JsonException;
        GiveResult? first = null;
        try
        {
            first = await Exchange(command).ConfigureAwait(false);
            if (first.Status != GiveStatus.Unconfirmed) return first;
        }
        catch (Exception ex) when (Interrupted(ex))
        {
            if (!sent) return new(GiveStatus.Rejected, "未連上當局加入服務，沒有送出修改。");
        }

        // 回覆遺失、部分發放或畫面尚未刷新時，只能查詢原編號。
        try
        {
            var lookup = await Exchange(command with { Lookup = true }).ConfigureAwait(false);
            if (lookup.Replay) return lookup;
        }
        catch (Exception ex) when (Interrupted(ex))
        {
            return first ?? new(GiveStatus.Unconfirmed, "收據查詢中斷，請核對遊戲背包，勿重複加入。");
        }
        return first ?? new(GiveStatus.Unconfirmed, "無法確認原操作，請核對遊戲背包，勿重複加入。");
    }

    internal static async IAsyncEnumerable<Reply> WatchAsync(string name, int itemTid,
        [EnumeratorCancellation] CancellationToken stop)
    {
        if (itemTid <= 0) throw new ArgumentOutOfRangeException(nameof(itemTid));
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        // 舊客戶端離線時，遊戲端可能仍在等待主執行緒完成上一筆讀取（最多兩秒）。
        try { await pipe.ConnectAsync(3000, stop).ConfigureAwait(false); }
        catch (TimeoutException ex)
        {
            stop.ThrowIfCancellationRequested();
            throw new TimeoutException(RealtimePipe.ConnectionHint(), ex);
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
