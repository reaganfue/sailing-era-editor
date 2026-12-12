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

    internal void Update(Func<int, InventoryReading?> read)
    {
        var request = Interlocked.Exchange(ref pending, null);
        if (request == null || request.Token.IsCancellationRequested) return;
        try { request.Result.TrySetResult(read(request.Item)); }
        catch (Exception ex) { request.Result.TrySetException(ex); }
    }
}
