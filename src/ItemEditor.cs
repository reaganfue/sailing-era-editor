using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static (int Owned, int Room, string Description, string Reason) Stock(SaveFile file, Item item, CargoStore? store)
    {
        if (store!=null)
        {
            var cargo=SaveFile.WarehouseStatus(store,item.Id);
            return (cargo.Quantity,cargo.Room,
                $"{PortName(store.PortId)} #{store.PortId}　·　倉庫持有 {cargo.Quantity} 件　·　空位 {store.Capacity-store.Units.Length} 格　·　管理費 {(store.CostDate ?? 0):N0}",cargo.Reason);
        }
        if (item.Category is "書籍" or "藏寶圖")
        {
            var stock=file.ReadCollectible(item.Id);
            return (stock.Quantity,stock.Room,$"背包持有 {stock.Quantity} 件　·　{stock.Note}",stock.Reason);
        }
        if (item.Category == "裝備")
        {
            var gear = file.ReadEquipment(item.Id);
            return (gear.Quantity, gear.Room, $"持有 {gear.Quantity} 件，穿戴中 {gear.Worn} 件　·　可加入 {gear.Room} 件", gear.Reason);
        }
        if (item.Category == "船材")
        {
            var stock = file.ReadInventoryStock(item.Id);
            int room=stock.Maximum-stock.Quantity;
            return (stock.Quantity,room,$"背包持有 {stock.Quantity} 件　·　可加入 {room} 件",stock.Reason);
        }
        if (item.Category!="貨物") throw new InvalidDataException("此類物品無法加入貨艙。");
        var hold = file.ReadCargo(item.Id);
        return (hold.Quantity, hold.Room, $"艦隊持有 {hold.Quantity} 件　·　計入常駐加成後可加入 {hold.Room} 件", hold.Reason);
    }

    private SaveEditor StockEditor(SlotRow row,Item item,CargoStore? store=null)
    {
        var file = row.File!;
        var stock = store!=null ? SaveFile.WarehouseStock(store,item.Id) : file.ReadInventoryStock(item.Id);
        bool cargo = item.Category=="貨物";
        string container = store!=null ? $"{PortName(store.PortId)} #{store.PortId} 港口倉庫" :
            cargo ? "主角艦隊貨艙" : "船員背包";
        string note = cargo ? "減少時從清單末端扣除普通貨品，保留其他貨品的買價與品質。增加時用初始品質，成本為 0。":
            item.Category=="船材" ? "船材每件佔一格，減少時由末端扣除同種船材。保留造船進度、船裝及貨艙。" :
            "每件各佔一格，減少時由清單末端扣除同種物品。保留穿戴紀錄與其他物品。";
        if (store!=null) note+=$" 移除不會轉入艦隊。保留管理費 {(store.CostDate ?? 0):N0} 和金幣，交由遊戲結算。";
        bool editable = stock.Reason.Length==0;
        var amount = NumberInput("目標件數",stock.Quantity);
        amount.Width=115;
        amount.IsEnabled=editable;
        var delta = Note("",Teal);
        int Target()
        {
            int n=ReadNumber(amount,"目標件數");
            stock.Validate(n);
            return n;
        }
        string Summary(int n)
        {
            int diff = n-stock.Quantity;
            string change = diff==0 ? "不變" : diff>0 ? $"增加 {diff} 件" : $"移除 {-diff} 件";
            string cost = cargo && diff<0 ? $"　·　移除批次的買價合計 {stock.Prices.Take(-diff).Sum(x=>(long)x):N0}，不退還金幣。" : "";
            string room = store!=null || item.Category=="船材" ? $"　·　{(store!=null ? "倉庫" : "背包")}空位 {stock.Maximum-stock.Quantity} → {stock.Maximum-n} 格" : "";
            return $"持有 {stock.Quantity} → {n} 件　·　{change}{cost}{room}";
        }
        void Refresh()
        {
            try { delta.Text=Summary(Target()); delta.Foreground=Ink(Teal); }
            catch (InvalidDataException e) { delta.Text=e.Message; delta.Foreground=Ink("#A1411F"); }
        }
        amount.TextChanged+=(_,_)=>Refresh();
        Refresh();
        var limits = Stack(LabelText($"目前 {stock.Quantity} 件　·　可設 {stock.Minimum} 至 {stock.Maximum} 件",15),
            Note(stock.Minimum>0 && cargo ? $"保留 {stock.Minimum} 件特殊貨品或未核對的項目。" : "輸入修改後的最終件數。"));
        var fill = ActionButton("填滿空位",()=>amount.Text=stock.Maximum.ToString());
        fill.IsEnabled=editable && stock.Maximum>stock.Quantity;
        var content = Card(Stack(LabelText($"{item.Name}　#{item.Id}　·　{container}",18,Dark,true),
            Line(editable ? limits : Note($"存檔持有 {stock.Quantity} 件　·　僅供查閱")),
            Line(Split(LabelText("目標件數",15),Split(amount,fill,gap:8))),Line(delta),
            Note(editable ? note+" 已有的取得紀錄不會因數量歸零而刪除。" : "請按「取消」返回圖鑑。")));
        SavePlan Prepare()
        {
            int n=Target();
            string summary=$"{row.Name}　·　{container}\n{item.Name}　#{item.Id}\n{Summary(n)}\n\n{note}\n首次取得會新增取得紀錄，歸零保留紀錄。";
            if (store!=null) return new(summary,()=>file.WithWarehouseStock(store.PortId,item.Id,n),
                bytes=>file.VerifyWarehouseStock(bytes,store.PortId,item.Id,n));
            return new(summary,
                ()=>file.WithInventoryStock(item.Id,n),bytes=>file.VerifyInventoryStock(bytes,item.Id,n));
        }
        content.ToolTip=amount.ToolTip=item.Tip($"持有 {stock.Quantity} 件　·　可設 {stock.Minimum} 至 {stock.Maximum} 件\n{note}");
        ToolTipService.SetShowDuration(content,20000);
        ToolTipService.SetShowDuration(amount,20000);
        var editor=new SaveEditor(this,row,store==null ? "存檔數量" : "倉庫數量",$"{item.Group}　·　僅影響所選存檔，不更動當局背包。",content,Prepare,810,560,showDetails:false);
        amount.TextChanged+=(_,_)=>editor.DraftChanged();
        return editor;
    }

    private SaveEditor ItemEditor(SlotRow row, Item item, CargoStore? store)
    {
        var file = row.File!;
        var stock = Stock(file, item,store);
        bool equip = item.Category == "裝備";
        bool material = item.Category == "船材";
        bool collectible = item.Category is "書籍" or "藏寶圖";
        string container = store!=null ? $"{PortName(store.PortId)} #{store.PortId} 港口倉庫" :
            material || collectible ? "背包" : equip ? "船員背包" : "主角艦隊貨艙";
        string note = equip ? "每件裝備各占一格，加入後未穿戴。保留目前穿戴與派任。" :
            material ? "每件船材占一格。保留造船進度、船裝及貨艙。" :
            collectible ? "限首次加入一件。保留閱讀、任務、線索與領獎進度。" :
            store!=null ? "只增加此港倉庫的普通貨品，採初始品質，成本為 0。保留艦隊貨艙、原計費紀錄和金幣，交由遊戲結算。" :
            "每件普通貨品各占一格，使用資料表初始品質，入手成本為 0。已計入常駐艙位加成，保留補給占用。";
        if (SaveFile.HiddenCargo(item.Id)) note+=" 此貨品在原版圖鑑隱藏，遊戲內用途尚未確認。";
        var amount = NumberInput("加入件數",1);
        amount.Width = 106;
        var delta = LabelText("", 15, Teal, true, new Thickness(0,16,0,12));
        int Amount()
        {
            if (stock.Reason.Length != 0) throw new InvalidDataException(stock.Reason);
            int value = ReadNumber(amount, "加入件數");
            if (value < 1 || value > stock.Room) throw new InvalidDataException($"請輸入 1 至 {stock.Room} 件。");
            return value;
        }
        amount.IsReadOnly=collectible;
        string Summary(int n) => $"持有 {stock.Owned} → {stock.Owned + n} 件" +
            (collectible ? "　·　占用背包 1 格" : $"　·　空位 {stock.Room} → {stock.Room - n} 格");
        void Refresh()
        {
            try { delta.Text = Summary(Amount()); delta.Foreground = Ink(Teal); }
            catch (InvalidDataException ex) { delta.Text = ex.Message; delta.Foreground = Ink("#A1411F"); }
        }
        amount.TextChanged += (_,_) => Refresh();
        Refresh();
        var content = Card(Stack(LabelText($"{item.Name}   #{item.Id}", 19, Dark, true), Line(Note(stock.Description)),
            equip ? Note($"裝備效果　{GearEffects(item.Id)}",Dark) : Note(DiscoveryCatalog.Current.ItemDescription(item.Id),Dark),
            Split(LabelText("加入件數", 15), collectible ? amount : Split(amount, ActionButton("填滿空位", () => amount.Text = stock.Room.ToString()),gap:10)),
            delta, Note(note+" 首次取得會同步更新取得紀錄。可撤回草稿，寫回後可從備份還原整槽。")));
        content.ToolTip=amount.ToolTip=item.Tip(stock.Description+"\n"+note);
        SavePlan Prepare()
        {
            int n = Amount();
            string summary=$"{row.Name}　·　{container}\n{item.Name}  #{item.Id}　加入 {n} 件\n{Summary(n)}\n\n{note}\n首次取得時會一併更新物品取得紀錄。";
            if (store!=null) return new(summary,()=>file.WithWarehouseCargo(store.PortId,item.Id,n),
                bytes=>file.VerifyWarehouseCargo(bytes,store.PortId,item.Id,n));
            if (collectible) return new(summary,()=>file.WithCollectible(item.Id,n),bytes=>file.VerifyCollectible(bytes,item.Id,n));
            if (material) return new(summary,()=>file.WithInventoryStock(item.Id,stock.Owned+n),
                bytes=>file.VerifyInventoryStock(bytes,item.Id,stock.Owned+n));
            if (equip) return new(summary,()=>file.WithEquipment(item.Id,n),bytes=>file.VerifyEquipment(bytes,item.Id,n));
            return new(summary,()=>file.WithCargo(item.Id,n),bytes=>file.VerifyCargo(bytes,item.Id,n));
        }
        ToolTipService.SetShowDuration(content,20000);
        ToolTipService.SetShowDuration(amount,20000);
        var editor=new SaveEditor(this,row,$"加入{container}",$"{item.Group}　/　{item.Subgroup}　·　只修改所選存檔，不會即時發放。",content,Prepare,810,540,showDetails:false);
        amount.TextChanged+=(_,_)=>editor.DraftChanged();
        return editor;
    }
}
