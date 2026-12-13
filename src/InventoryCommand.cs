using System;
using System.Linq;
using System.Text.Json;

namespace SailingEra;

// 與唯讀監看分開，僅能加入已核對的背包物品或查詢同一筆操作。
internal sealed record InventoryCommand(string Protocol, string Build, Guid InstanceId, Guid WriteSession,
    Guid OperationId, Guid SessionId, int HeroId, int PortId, int ItemTid, int Before, int Room, int Quantity,
    bool Lookup)
{
    internal const string Version = "SailingEra.Inventory.Give/1";
    internal GiveItem Request() => new(OperationId, new(SessionId, "背包", ItemTid), Quantity, Before, Room);

    internal static InventoryCommand? Parse(ReadOnlyMemory<byte> bytes, string build, Guid instance)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        var keys = root.EnumerateObject().Select(p => p.Name).ToArray();
        if (keys.Length != 13 || keys.Distinct().Count() != 13 || keys.Any(key => key is not
            ("Protocol" or "Build" or "InstanceId" or "WriteSession" or "OperationId" or "SessionId" or
             "HeroId" or "PortId" or "ItemTid" or "Before" or "Room" or "Quantity" or "Lookup"))) return null;
        var c = root.Deserialize<InventoryCommand>();
        if (c == null || c.Protocol != Version || c.Build != build || c.InstanceId != instance ||
            c.OperationId == Guid.Empty || c.SessionId == Guid.Empty || c.WriteSession == Guid.Empty ||
            c.HeroId <= 0 || c.PortId < 0 || !LiveInventory.Supports(c.ItemTid) ||
            c.Before < 0 || c.Room > int.MaxValue - c.Before || c.Quantity <= 0 || c.Quantity > c.Room)
            return null;
        return c;
    }
}

internal sealed record InventoryReceipt(string Protocol, string Build, Guid InstanceId, Guid OperationId,
    GiveResult Result);
