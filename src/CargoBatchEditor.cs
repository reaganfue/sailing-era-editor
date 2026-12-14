using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor CargoBatchEditor(SlotRow row, Item item,CargoStore? selectedStore=null)
    {
        var file = row.File!;
        string container=selectedStore==null ? "艦隊" : $"{PortName(selectedStore.PortId)} #{selectedStore.PortId} 倉庫";
        var units = (selectedStore?.Units ?? file.ReadCargoUnits()).Where(u=>u.Id == item.Id).ToArray();
        var editable = units.Where(u=>u.LockReason == null).ToArray();
        int initial = units.FirstOrDefault()?.InitialQuality ?? 0;
        CargoStore[] stores=[];
        string? storeIssue=null;
        try { if (selectedStore==null) stores=file.ReadCargoStores().Where(s=>s.Units.Any(u=>u.Id==item.Id)).ToArray(); }
        catch (InvalidDataException ex) { storeIssue=ex.Message; }
        var options = units.Select((u,i) =>
            $"第 {i+1} 件　品質 {u.Quality}　買價 {u.BuyPrice:N0}　識別碼 {u.Guid}　{u.LockReason}").ToList();
        options.Insert(0,editable.Length > 0 ? $"全部可修改的普通貨品　{editable.Length} 件" :
            units.Length == 0 ? container+"未持有此貨品" : container+"僅持有受保護的貨品");
        var menu = Menu("貨品批次",options);
        menu.IsEnabled = units.Length > 0;
        var quality = NumberInput("貨品品質",0);
        var price = NumberInput("買入成本",0);
        quality.Width = price.Width = 130;
        var refill = ActionButton("回復初始品質",()=>quality.Text=initial.ToString());
        var current = Note("",Teal);
        var target = Note("");
        CargoUnit[] Selected() => menu.SelectedIndex > 0 ? [units[menu.SelectedIndex-1]] : editable;

        void Select()
        {
            var selected = Selected();
            var unit = selected.Length == 1 ? selected[0] : null;
            bool canEdit = row.Index != null && selected.Length != 0 && unit?.LockReason == null;
            quality.IsEnabled = price.IsEnabled = refill.IsEnabled = canEdit;
            quality.Text = unit?.Quality.ToString() ?? "";
            price.Text = unit?.BuyPrice.ToString() ?? "";
            current.Text = selected.Length == 0 ? options[0] + "，僅供查閱。" :
                unit?.LockReason != null ? unit.LockReason + "，僅供查閱。" :
                $"原品質 {selected.Min(u=>u.Quality)} 至 {selected.Max(u=>u.Quality)}　·　買入成本合計 {selected.Sum(u=>(long)u.BuyPrice):N0} 金幣";
        }
        CargoBatch Target()
        {
            var selected = Selected();
            if (selected.Length==0 || selected.Any(u=>u.LockReason!=null))
                throw new InvalidDataException("沒有可修改的普通貨品。");
            int? q = string.IsNullOrWhiteSpace(quality.Text) ? null : ReadNumber(quality,"貨品品質");
            int? p = string.IsNullOrWhiteSpace(price.Text) ? null : ReadNumber(price,"買入成本");
            if (q == null && p == null) throw new InvalidDataException("請填寫品質或買入成本。留空的欄位會逐件保留原值。");
            if (q <= 0 || q > initial) throw new InvalidDataException($"品質請輸入 1 至初始值 {initial}。");
            return new(selected,q,p,selectedStore?.PortId);
        }
        static string Description(CargoBatch batch)
        {
            int changed = batch.Units.Count(u=>(batch.Quality ?? u.Quality) != u.Quality || (batch.BuyPrice ?? u.BuyPrice) != u.BuyPrice);
            long total = batch.Units.Sum(u=>(long)(batch.BuyPrice ?? u.BuyPrice));
            return $"選取 {batch.Units.Length} 件，變更 {changed} 件　·　新成本合計 {total:N0} 金幣";
        }
        void Refresh()
        {
            if (!quality.IsEnabled) { target.Text = "此項目僅供查閱。"; return; }
            try { target.Text = Description(Target()); target.Foreground = Ink(Teal); }
            catch (InvalidDataException ex) { target.Text = ex.Message; target.Foreground = Ink(Muted); }
        }
        quality.TextChanged += (_,_)=>Refresh();
        price.TextChanged += (_,_)=>Refresh();
        menu.SelectionChanged += (_,_)=>{ Select(); Refresh(); };
        menu.SelectedIndex = editable.Length == 0 && units.Length > 0 ? 1 : 0;

        string note = selectedStore==null ? "只改主角艦隊共用貨艙，保留件數、特級與狀態。買價不會增減金幣，也不會變更港口行情或倉庫。" :
            $"只改{container}的普通貨品。保留件數、特級、艦隊、其他港口、金幣及管理費 {(selectedStore.CostDate ?? 0):N0}。費用交由遊戲結算。";
        var body = Stack(Split(LabelText($"{item.Name}　#{item.Id}",18,Dark,true),
                Badge($"{container} {units.Length} 件　·　保護 {units.Length-editable.Length} 件")),
            Line(menu), Line(current));
        if (units.Length > 0)
        {
            body.Children.Add(Line(Split(LabelText($"貨品品質　1 至 {initial}"),Split(quality,refill,gap:8))));
            body.Children.Add(Line(Split(LabelText("買入成本　每件金幣數，0 表示無成本"),price)));
            body.Children.Add(Line(target));
        }
        body.Children.Add(Note(note));
        var warehouse = Stack(LabelText("商港倉庫　·　僅供查閱",15,Dark,true));
        if (storeIssue!=null) warehouse.Children.Add(Note("倉庫數量未核對。"+storeIssue));
        else if (stores.Length == 0) warehouse.Children.Add(Note("各商港倉庫均未存放此貨品。"));
        foreach (var store in stores)
        {
            var stored = store.Units.Where(u=>u.Id == item.Id).ToArray();
            string title = $"{PortName(store.PortId)}　#{store.PortId}　·　{stored.Length} 件　·　倉庫已用 {store.Units.Length} / {store.Capacity} 格";
            warehouse.Children.Add(Line(Split(LabelText(title),Badge(store.CostDate == null ? "無計費紀錄" : "有計費紀錄"))));
            foreach (var group in stored.GroupBy(u=>(u.Quality,u.BuyPrice,u.LockReason)))
                warehouse.Children.Add(Note($"{group.Count()} 件　·　品質 {group.Key.Quality}　·　每件買價 {group.Key.BuyPrice:N0}　{group.Key.LockReason}"));
        }
        SavePlan Prepare()
        {
            var batch = Target();
            var before = batch.Units.GroupBy(u=>(u.Quality,u.BuyPrice)).Select(g=>
                $"{g.Count()} 件　品質 {g.Key.Quality} → {batch.Quality ?? g.Key.Quality}　·　買價 {g.Key.BuyPrice:N0} → {batch.BuyPrice ?? g.Key.BuyPrice:N0}");
            string scope = batch.Units.Length == 1 ? $"識別碼 {batch.Units[0].Guid}" : "全部可修改的普通貨品";
            string summary = $"{row.Name}　·　{container}　·　{item.Name}　#{item.Id}　·　{scope}\n{Description(batch)}\n\n" +
                string.Join("\n",before) + "\n\n" + note;
            return new(summary,()=>file.WithCargoBatch(batch),bytes=>file.VerifyCargoBatch(bytes,batch));
        }
        return new(this,row,selectedStore==null ? "貨品品質與成本" : "倉庫品質與成本","可選一件或同品項的普通貨品。留空的欄位逐件保留原值，切換選取範圍會重設輸入。",
            selectedStore==null ? Stack(Card(body),Card(warehouse)) : Card(body),Prepare,850,670);
    }
}
