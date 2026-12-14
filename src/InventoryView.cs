using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record InventoryAmount(long Count, int? Worn = null);
internal sealed record InventoryTotals(int Used, int Capacity, Dictionary<int,InventoryAmount> Items)
{
    internal static InventoryTotals Cargo(CargoUnit[] units, int capacity) =>
        new(units.Length,capacity,units.GroupBy(u=>u.Id).ToDictionary(g=>g.Key,g=>new InventoryAmount(g.Count())));
}

internal sealed partial class SaveFile
{
    internal InventoryTotals ReadBagTotals()
    {
        var stock = EquipmentInventory();
        var worn = stock.Items.GroupBy(g=>g.Item.Id).ToDictionary(g=>g.Key,g=>g.Count(x=>x.Owner!=0));
        return new(stock.Bag.Length,stock.Capacity,stock.Bag.GroupBy(e=>e.Id).ToDictionary(g=>g.Key,
            g=>new InventoryAmount(g.Sum(e=>(long)e.Count),worn.TryGetValue(g.Key,out int n) ? n : null)));
    }

    internal InventoryTotals ReadHoldTotals()
    {
        var hold = ReadCargoHold();
        return InventoryTotals.Cargo(hold.Entries.Select(ReadCargoUnit).ToArray(),hold.Slots);
    }
}

public partial class BridgeWindow
{
    private int inventoryContainer, warehousePort;
    private bool heldOnly;

    private sealed record InventoryLine(Item Item, string Container, long? Quantity, int? Worn)
    {
        public int Id => Item.Id;
        public string Name => Item.Name;
        public string Group => Item.Group;
        public string Subgroup => Item.Subgroup;
        public long? Free => Quantity-Worn;
        public System.Windows.Controls.ToolTip Tip => Item.Tip($"{Container}　" +
            (Quantity is long count ? $"持有 {count:N0} 件" : "數量未核對") +
            (Worn is int worn ? $"　·　穿戴 {worn} 件　·　未穿戴 {Free:N0} 件" : ""));
    }

    private sealed record WarehouseOption(CargoStore Store)
    {
        public override string ToString() =>
            $"{PortName(Store.PortId)}  #{Store.PortId}　·　{Store.Units.Length} / {Store.Capacity} 格";
    }

    // 每次換槽、載入草稿或重開頁面重新核對。單一容器讀取失敗時，保留其他容器與圖鑑。
    private sealed class InventoryView
    {
        internal readonly InventoryTotals? Bag, Hold;
        internal readonly WarehouseOption[] Stores = [];
        internal readonly string BagIssue = "請先選擇存檔。", HoldIssue = "請先選擇存檔。", StoreIssue = "請先選擇存檔。";

        internal InventoryView(SaveFile? file)
        {
            if (file==null) return;
            try { Bag=file.ReadBagTotals(); }
            catch (InvalidDataException e) { BagIssue=e.Message; }
            try { Hold=file.ReadHoldTotals(); }
            catch (InvalidDataException e) { HoldIssue=e.Message; }
            try
            {
                Stores=file.ReadCargoStores(checkFleet:Hold!=null).OrderByDescending(s=>s.Units.Length>0).ThenBy(s=>s.PortId)
                    .Select(s=>new WarehouseOption(s)).ToArray();
                StoreIssue=Stores.Length==0 ? "本槽未讀到商港倉庫。" : "請選擇商港倉庫。";
            }
            catch (InvalidDataException e) { StoreIssue=e.Message; }
        }

        internal static IEnumerable<InventoryLine> Rows(InventoryTotals? stock, bool cargo, string name)
        {
            // 保留原有清單順序，避免初次切到貨艙或倉庫時預選僅供查閱的水糧。
            var known = Items.Where(i=>(i.Category=="貨物")==cargo)
                .OrderBy(i=>SaveFile.HiddenCargo(i.Id)).ToArray();
            foreach (var item in known)
            {
                var amount=stock?.Items.GetValueOrDefault(item.Id);
                yield return new(item,name,stock==null ? null : amount?.Count ?? 0,
                    amount?.Worn ?? (stock!=null && item.Category=="裝備" ? 0 : null));
            }
            if (stock==null) yield break;
            foreach (var id in stock.Items.Keys.Except(known.Select(i=>i.Id)).Order())
            {
                var amount = stock.Items[id];
                yield return new(new("圖鑑外",id,$"未收錄的{(cargo ? "貨品" : "物品")}"),name,amount.Count,amount.Worn);
            }
        }
    }
}
