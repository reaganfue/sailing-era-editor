using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

// 管道逐筆送出請求，只有 Unity 的 Update 可以取出並讀取當局資料。
internal sealed class InventoryRequests
{
    private sealed record Request(int Item, TaskCompletionSource<InventoryReading?> Result, CancellationToken Token);
    private readonly HashSet<int> items = new();
    private Request? pending;
    private sealed record Command(InventoryCommand Value, TaskCompletionSource<GiveResult> Result, CancellationToken Token);
    private Command? command;

    internal InventoryRequests()
    {
        using var stream = typeof(InventoryRequests).Assembly.GetManifestResourceStream("ItemCatalog.tsv")
            ?? throw new InvalidDataException("缺少一般物品清單。");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is string line)
        {
            var fields = line.Split('\t');
            if (fields.Length == 3 && fields[0] == "一般物品") items.Add(int.Parse(fields[1]));
        }
        if (items.Count == 0) throw new InvalidDataException("一般物品清單為空。");
    }

    internal async Task<InventoryReading?> ReadAsync(int item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!items.Contains(item)) return null;
        var request = new Request(item, new(TaskCreationOptions.RunContinuationsAsynchronously), token);
        if (Interlocked.CompareExchange(ref pending, request, null) != null)
            throw new InvalidOperationException("上一次背包讀取尚未結束。");
        try { return await request.Result.Task.WaitAsync(token).ConfigureAwait(false); }
        finally { Interlocked.CompareExchange(ref pending, null, request); }
    }

    internal async Task<GiveResult> ExecuteAsync(InventoryCommand value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!items.Contains(value.ItemTid) || !LiveInventory.Supports(value.ItemTid))
            return new(GiveStatus.Rejected, "物品未開放當局加入。");
        var queued = new Command(value, new(TaskCreationOptions.RunContinuationsAsynchronously), token);
        if (Interlocked.CompareExchange(ref command, queued, null) != null)
            return new(GiveStatus.Unconfirmed, "上一筆操作尚未結束，請先核對背包。");
        try { return await queued.Result.Task.WaitAsync(token).ConfigureAwait(false); }
        finally { Interlocked.CompareExchange(ref command, null, queued); }
    }

    internal void Update(Func<int, InventoryReading?> read, LiveInventory? live = null)
    {
        var queued = Interlocked.Exchange(ref command, null);
        if (queued != null && !queued.Token.IsCancellationRequested)
        {
            try
            {
                var value = queued.Value;
                if (live == null) queued.Result.TrySetResult(new(GiveStatus.Rejected, "遊戲端僅供查閱。"));
                else if (value.Lookup) queued.Result.TrySetResult(live.Lookup(value.Request()));
                else
                {
                    var now = read(value.ItemTid);
                    if (now == null || now.SessionId != value.SessionId || now.HeroId != value.HeroId ||
                        now.PortId != value.PortId || now.ContainerId != "背包")
                        queued.Result.TrySetResult(new(GiveStatus.Rejected, "當局或地點已切換，請重新讀取。"));
                    else if (!queued.Token.IsCancellationRequested)
                        queued.Result.TrySetResult(live.Submit(value.Request()));
                }
            }
            catch (Exception ex) { queued.Result.TrySetException(ex); }
        }
        var request = Interlocked.Exchange(ref pending, null);
        if (request == null || request.Token.IsCancellationRequested) return;
        try { request.Result.TrySetResult(read(request.Item)); }
        catch (Exception ex) { request.Result.TrySetException(ex); }
    }
}
