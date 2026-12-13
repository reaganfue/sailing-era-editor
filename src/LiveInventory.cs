using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SailingEra;

// 每次讀檔（含同槽重讀）都要換 SessionId。Room 為可加入件數，未知時僅供查閱。
internal readonly record struct ItemTarget(Guid SessionId, string ContainerId, int ItemTid);
internal sealed record GiveItem(Guid OperationId, ItemTarget Target, int Quantity, int Before, int Room);
internal sealed record BagView(ItemTarget Target,
#if NET7_0_OR_GREATER
    [property: JsonRequired]
#endif
    int Count,
#if NET7_0_OR_GREATER
    [property: JsonRequired]
#endif
    int? Room, int? VisibleCount);
internal enum GiveStatus { Rejected, Unconfirmed, Verified }
internal sealed record GiveResult(GiveStatus Status, string Message, int? Count = null, bool Replay = false);

// 由遊戲內模組在主執行緒實作。Read 回報實際當局，斷線或物品不可用時回傳 null。
internal interface ILiveInventoryGame
{
    BagView? Read(ItemTarget target);
    // 再核對當局、容器、原值及容量，走遊戲正常給予流程。只有確定未發放才回傳 false。
    bool TryGive(GiveItem request);
    // 刷新並分別讀取庫存及遊戲介面的可見數量。尚未顯示時 VisibleCount 為 null。
    BagView? RefreshAndRead(ItemTarget target);
}

// 一局共用同一實例，在遊戲主執行緒依序處理。控制台重連時保留操作紀錄。
internal sealed class LiveInventory
{
    private readonly ILiveInventoryGame game;
    internal LiveInventory(ILiveInventoryGame game) => this.game = game;

    // Build 12609440。單件一格的一般物品，另須在當局核對實際定義及容量。
    internal static bool Supports(int itemTid) =>
        itemTid is >= 36000 and <= 36007 or >= 36009 and <= 36013 or >= 40001 and <= 40038;

    private readonly Dictionary<Guid, (GiveItem Request, GiveResult Result)> receipts = new();

    // 查單永遠不發放。只有原操作已完整入庫，才可用之後的畫面確認補足證據。
    internal GiveResult Lookup(GiveItem request)
    {
        if (!receipts.TryGetValue(request.OperationId, out var prior) || prior.Request != request)
            return new(GiveStatus.Unconfirmed, "找不到相符的發放紀錄，請先核對遊戲背包，勿重複加入。");
        var result = prior.Result;
        if (result.Status == GiveStatus.Unconfirmed && result.Count == request.Before + request.Quantity)
        {
            var now = game.Read(request.Target);
            if (now != null && now.Target == request.Target && now.Count == result.Count && now.VisibleCount == now.Count)
            {
                result = new(GiveStatus.Verified, "已入庫並在遊戲顯示。", now.Count);
                receipts[request.OperationId] = (request, result);
            }
        }
        return result with { Replay = true };
    }

    internal GiveResult Submit(GiveItem request)
    {
        var target = request.Target;
        if (receipts.TryGetValue(request.OperationId, out var prior))
            return prior.Request == request ? prior.Result with { Replay = true }
                : new(GiveStatus.Rejected, "同一操作編號的內容不同。");
        if (request.OperationId == Guid.Empty || target.SessionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(target.ContainerId) || target.ItemTid <= 0 ||
            request.Before < 0 || request.Quantity <= 0 || request.Quantity > request.Room ||
            request.Quantity > int.MaxValue - request.Before)
            return new(GiveStatus.Rejected, "目標或數量無效，請核對可加入件數。");

        GiveResult Record(GiveResult result)
        {
            receipts[request.OperationId] = (request, result);
            return result;
        }
        bool submitted = false;
        try
        {
            var before = game.Read(target);
            if (before == null) return Record(new(GiveStatus.Rejected, "尚未連線或物品不可用。"));
            if (before.Target != target || before.Count != request.Before || before.Room != request.Room)
                return Record(new(GiveStatus.Rejected, "當局、容器、數量或容量已變更，請重新預覽。"));

            // 先記錄再發放，即使回覆中斷也不可二次入庫。
            Record(new(GiveStatus.Unconfirmed, "已送出，等待遊戲確認。"));
            submitted = true;
            if (!game.TryGive(request)) return Record(new(GiveStatus.Rejected, "遊戲未接受這次給予。"));
            var after = game.RefreshAndRead(target);
            if (after == null || after.Target != target)
                return Record(new(GiveStatus.Unconfirmed, "無法核對原當局，請勿重複發放。"));
            if (after.Count != request.Before + request.Quantity)
                return Record(new(GiveStatus.Unconfirmed, "入庫數量與預期不同，請勿重複發放。", after.Count));
            if (after.VisibleCount != after.Count)
                return Record(new(GiveStatus.Unconfirmed, "庫存已更新，遊戲畫面尚未確認。", after.Count));
            return Record(new(GiveStatus.Verified, "已入庫並在遊戲顯示。", after.Count));
        }
        catch (Exception ex)
        {
            return Record(submitted
                ? new(GiveStatus.Unconfirmed, $"結果未確認，請勿重複發放。{ex.Message}")
                : new(GiveStatus.Rejected, $"查詢失敗，未發放。{ex.Message}"));
        }
    }
}
