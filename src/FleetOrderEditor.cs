using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor FleetOrderEditor(SlotRow row, long selectedShip)
    {
        var file = row.File!;
        var fleet = file.ReadFleet();
        int selectedIndex = Array.FindIndex(fleet, s => s.Guid == selectedShip);
        if (selectedIndex < 0) throw new InvalidDataException("請重新選擇編隊船隻。");
        string Title(int i) => $"{ShipName(fleet[i],i)}　·　識別碼 {fleet[i].Guid}";
        var targets = Enumerable.Range(0,fleet.Length).Where(i=>i!=selectedIndex).ToArray();
        var labels = targets.ToDictionary(i=>ShipName(fleet[i],i),i=>fleet[i].Type);
        var other = Menu("交換船隻", labels.Keys.Prepend("請選擇另一艘船").ToArray());
        DescribeOptions<string>(other,label=>labels.TryGetValue(label,out var type) ? type.Tip : null);
        other.SelectedIndex = 0;
        var details = Note("",Dark);
        var change = LabelText("選擇要互換的船隻",16,Teal,true);
        const string note = "只在商港內調整。船型、船裝、艙種、水手、貨品與艦隊歷練保持原值。讀檔後請核對船序、派任與旗艦加成。";
        (long Id,string Description) Describe()
        {
            if (other.SelectedIndex <= 0) throw new InvalidDataException("請先選擇另一艘船。");
            int second = targets[other.SelectedIndex-1];
            var plan = file.ReadFleetOrder(selectedShip,fleet[second].Guid);
            int a = plan.First, b = plan.Second;
            var text = new StringBuilder().AppendLine(Title(a)).AppendLine($"↔ {Title(b)}");
            if (a == 0)
            {
                text.AppendLine().AppendLine($"旗艦　{fleet[0].Name} → {fleet[b].Name}");
                foreach (var move in plan.Transfers)
                {
                    int id = move.From.HeroId;
                    string name = id >= 6001 ? SocialName(id) : Game.Hero(id);
                    text.AppendLine($"{name}  #{id}　{move.From.Name}　第 {move.From.Position} 艙 → 第 {move.To.Position} 艙");
                }
                text.Append(fleet[b].Captain == 0 ? "原旗艦改為無船長的僚艦。" :
                    $"{Game.Hero(fleet[b].Captain)}  #{fleet[b].Captain} 轉任原旗艦的船長。");
            }
            else text.Append("兩艘僚艦只交換編隊位置。旗艦和所有人的職務不變。");
            return (fleet[second].Guid,text.ToString());
        }
        other.SelectionChanged += (_,_) =>
        {
            try
            {
                details.Text = Describe().Description;
                change.Text = selectedIndex == 0 || targets[other.SelectedIndex-1] == 0 ? "更換旗艦與轉移職務" : "交換僚艦順序";
            }
            catch (InvalidDataException ex) { change.Text = "無法交換"; details.Text = ex.Message; }
        };
        var form = Stack(Card(Stack(LabelText(Title(selectedIndex),16,Dark,true),
            Line(Split(LabelText("交換對象"),other,20)),Line(change),details)),Line(Note(note)));
        SavePlan Prepare()
        {
            var (id,description) = Describe();
            return new($"{change.Text}\n\n{description}\n\n{note}",
                () => file.WithFleetOrder(selectedShip,id), bytes=>file.VerifyFleetOrder(bytes,selectedShip,id));
        }
        return new(this,row,"艦隊編隊","選定一艘僚艦互換順序。涉及旗艦時，全部職務須能轉到新船的同類艙室。",
            form,Prepare,875,690);
    }
}
