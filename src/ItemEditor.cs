using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static (int Owned, int Room, string Description, string Reason) Stock(SaveFile file, Item item)
    {
        if (item.Category == "裝備")
        {
            var gear = file.ReadEquipment(item.Id);
            return (gear.Quantity, gear.Room, $"持有 {gear.Quantity} 件，穿戴中 {gear.Worn} 件　·　可加入 {gear.Room} 件", gear.Reason);
        }
        var hold = file.ReadCargo(item.Id);
        return (hold.Quantity, hold.Room, $"艦隊持有 {hold.Quantity} 件　·　基本貨艙可加入 {hold.Room} 件", hold.Reason);
    }

    private SaveEditor ItemEditor(SlotRow row, Item item)
    {
        var file = row.File!;
        var stock = Stock(file, item);
        bool equip = item.Category == "裝備";
        string container = equip ? "船員背包" : "主角艦隊貨艙";
        string note = equip ? "每件裝備各占一格，加入後未穿戴。保留目前穿戴與派任。" :
            "每件普通貨品各占一格，使用資料表初始品質，入手成本為 0。額外艙位加成不計入可用空間。";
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
        string Summary(int n) => $"持有 {stock.Owned} → {stock.Owned + n} 件　·　空位 {stock.Room} → {stock.Room - n} 格";
        void Refresh()
        {
            try { delta.Text = Summary(Amount()); delta.Foreground = Ink(Teal); }
            catch (InvalidDataException ex) { delta.Text = ex.Message; delta.Foreground = Ink("#A1411F"); }
        }
        amount.TextChanged += (_,_) => Refresh();
        Refresh();
        var content = Card(Stack(LabelText($"{item.Name}   #{item.Id}", 19, Dark, true), Line(Note(stock.Description)),
            Split(LabelText("加入件數", 15), Split(amount, ActionButton("填滿空位", () => amount.Text = stock.Room.ToString()),gap:10)),
            delta, Note(note)));
        SavePlan Prepare()
        {
            int n = Amount();
            return new($"{row.Name}　·　{container}\n{item.Name}  #{item.Id}　加入 {n} 件\n{Summary(n)}\n\n{note}\n首次取得時會一併更新物品取得紀錄。",
                () => equip ? file.WithEquipment(item.Id,n) : file.WithCargo(item.Id,n),
                bytes =>
                {
                    if (equip) file.VerifyEquipment(bytes,item.Id,n);
                    else file.VerifyCargo(bytes,item.Id,n);
                });
        }
        return new(this,row,$"加入{container}",$"{item.Group}　/　{item.Subgroup}　·　只修改所選存檔，不會即時發放。",content,Prepare,810,540);
    }
}
