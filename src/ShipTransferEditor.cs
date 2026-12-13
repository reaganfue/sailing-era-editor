using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private sealed record TransferSource(SlotRow Row,FleetShip Ship,int Position)
    {
        public override string ToString() =>
            $"{Row.Title}　·　{Row.Name}　·　{ShipName(Ship,Position)} {Ship.Type.Name}　·　{Row.File!.Date}";
    }

    internal SaveEditor ShipTransferEditor(SlotRow row,FleetShip ship)
    {
        var options=new List<TransferSource>();
        var issues=new List<string>();
        foreach (var slot in SlotChoice.Items.OfType<Choice>().Select(c=>c.Row).Where(r=>r.Slot!=row.Slot).OrderBy(r=>r.Slot))
        {
            if (slot.File==null || slot.Index==null || slot.Error!=null)
            {
                issues.Add($"存檔 {slot.Slot}　{slot.Error ?? "無法核對索引"}");
                continue;
            }
            try
            {
                options.AddRange(slot.File.ReadFleet().Select((s,i)=>new TransferSource(slot,s,i)));
            }
            catch (InvalidDataException ex) { issues.Add($"存檔 {slot.Slot}　{ex.Message}"); }
        }
        string target=$"{row.Title}　·　{row.Name}　·　{ship.Name}　·　{ship.Type.Name} #{ship.ShipId}";
        const string note="換型先套用新船名與出廠配置，解除目的船原艙派任，再套用勾選的差異。保留船長及船隻詞條。";
        var mode=Menu("來源船型範圍",new[]{"同型船","換型並套用"});
        mode.SelectedIndex=0;
        bool Changing() => mode.SelectedIndex==1;
        var sameTypeSources=options.Where(s=>s.Ship.ShipId==ship.ShipId).ToArray();
        TransferSource[]? refitSources=null;
        string? refitIssue=null;
        var menu=Menu("來源同型船",sameTypeSources);
        DescribeOptions<TransferSource>(menu,source=>source.Ship.Type.Tip);
        var model=Note("",Dark);
        FleetShip comparison=ship;
        var list=new System.Windows.Controls.Primitives.UniformGrid {Columns=2};
        var selection=new Dictionary<int,CheckBox>();
        var layouts=new StackPanel();
        var parts=new Dictionary<TransferPart,CheckBox>();
        var partStatus=Note("",Dark);
        void MarkLayout(bool check)
        {
            foreach (var box in parts.Values.Where(b=>b.IsEnabled)) box.IsChecked=check;
        }
        var status=Note("",Dark);
        void Mark(bool check)
        {
            foreach (var box in selection.Values) box.IsChecked=check;
        }
        void Update()
        {
            comparison=ship;
            model.Text=Changing() ? "會先用出廠配置更換目的船型。其餘差異預設不勾選。" :
                "只套用勾選的基礎值與配置。";
            list.Children.Clear();
            selection.Clear();
            layouts.Children.Clear();
            parts.Clear();
            partStatus.Text="選擇來源後可比對船裝與艙室。";
            if (menu.SelectedItem is not TransferSource source)
            {
                status.Text=menu.Items.Count==0 ? (Changing() ? refitIssue : null) ??
                    "同目錄的其他存檔沒有符合範圍的來源船。" :
                    $"共 {menu.Items.Count} 艘，請選擇來源。來源存檔保持不變。";
                return;
            }
            if (Changing())
            {
                try
                {
                    ShipTransfer.ChangeModel(row.File!,ship.Guid,source.Ship.ShipId,out comparison);
                    model.Text=ModelSummary(ship,comparison);
                }
                catch (InvalidDataException ex)
                {
                    model.Text=$"無法換成 {source.Ship.Type}。{ex.Message}";
                    status.Text="請改選其他船型或切回同型船。";
                    partStatus.Text="換型條件不符，無法套用配置。";
                    return;
                }
            }
            foreach (var pair in comparison.Stats.OrderBy(x=>x.Key))
            {
                int id=pair.Key;
                if (id==38 || !source.Ship.Stats.TryGetValue(id,out var incoming) || incoming.Base==pair.Value.Base) continue;
                var stat=pair.Value;
                var box=new CheckBox
                {
                    IsChecked=!Changing(), Margin=new Thickness(2,7,5,7),
                    Content=$"{stat.Name}　{Number(stat.Base)} → {Number(incoming.Base)}",
                    ToolTip=$"目的原始值 {Number(stat.Origin)}　來源原始值 {Number(incoming.Origin)}"
                };
                AutomationProperties.SetName(box,stat.Name);
                selection.Add(id,box);
                list.Children.Add(box);
            }
            status.Text=selection.Count==0 ? "兩船可套用的基礎數值相同。" :
                $"共 {selection.Count} 項差異　·　目的基礎值 → 來源基礎值。確認前會列出連動的現值及原始值。";
            if (selection.Keys.Any(k=>source.Ship.Stats[k].Origin!=source.Ship.Stats[k].Base))
                status.Text+="\n來源有基礎值與原始值不同的項目。套用後將兩者一併設為來源基礎值。";
            foreach (var part in ShipTransfer.Differences(comparison,source.Ship))
            {
                var box=new CheckBox
                {
                    IsChecked=false,IsEnabled=part.Locked==null,Margin=new Thickness(2,6,2,5),
                    Content=Note(part.Text+(part.Locked==null ? "" : "\n"+part.Locked),Dark)
                };
                AutomationProperties.SetName(box,part.Text);
                parts.Add(part,box);
                layouts.Children.Add(box);
            }
            partStatus.Text=parts.Count==0 ? "沒有可對照的配置差異。" :
                $"船裝與艙室　·　{parts.Count} 項差異，{parts.Values.Count(b=>b.IsEnabled)} 項可選。\n依同類裝備槽與艙位對應，不帶入來源船員。";
        }
        menu.SelectionChanged+=(_,_)=>Update();
        mode.SelectionChanged+=(_,_)=>
        {
            if (Changing() && refitSources==null)
            {
                var (types,reason)=row.File!.ReadShipModelChoices(ship.Guid);
                var eligible=types.Select(t=>t.Id).ToHashSet();
                refitSources=options.Where(s=>eligible.Contains(s.Ship.ShipId)).ToArray();
                refitIssue=reason;
            }
            menu.SelectedIndex=-1;
            AutomationProperties.SetName(menu,Changing() ? "來源其他船型" : "來源同型船");
            menu.ItemsSource=Changing() ? refitSources : sameTypeSources;
            Update();
        };
        Update();
        var form=Stack(Card(Stack(LabelText("目的船",15,Teal,true),Line(Note(target,Dark)),
                LabelText("來源船型範圍與船隻",15,Teal,true),Line(Split(mode,menu,24,8)),Line(model),Note(note))),
            Card(Stack(Line(Split(status,Split(ActionButton("全選差異",()=>Mark(true),true),
                ActionButton("全部清除",()=>{ Mark(false); MarkLayout(false); },true),gap:6))),list)),
            Card(Stack(Line(Split(partStatus,Split(ActionButton("全選配置",()=>MarkLayout(true),true),
                ActionButton("清除配置",()=>MarkLayout(false),true),gap:6))),layouts)));
        if (issues.Count>0) form.Children.Add(Note("略過無法核對的存檔\n"+string.Join("\n",issues)));
        SavePlan Prepare()
        {
            if (menu.SelectedItem is not TransferSource source)
                throw new InvalidDataException("請先選擇其他槽位的來源船。");
            int[] ids=selection.Where(pair=>pair.Value.IsChecked==true).Select(pair=>pair.Key).ToArray();
            var chosen=parts.Where(pair=>pair.Value.IsChecked==true).Select(pair=>pair.Key).ToArray();
            var transfer=new ShipTransfer(row,ship.Guid,source.Row,source.Ship.Guid,ids,chosen,Changing());
            var summary=new StringBuilder($"來源船　{source}\n目的船　{target}\n\n");
            if (Changing()) summary.AppendLine(model.Text);
            if (Changing() && (transfer.Changes.Length>0 || chosen.Length>0))
                summary.AppendLine("\n換型後再套用以下差異");
            foreach (var stat in transfer.Changes)
            {
                var before=comparison.Stats[stat.Id];
                string name=stat.Id==38 ? "接舷速度（連動）" : stat.Name;
                summary.Append($"{name}　{Number(before.Base)} → {Number(stat.Base)}");
                if (before.Origin!=before.Base) summary.Append($"　原始值 {Number(before.Origin)} → {Number(stat.Origin)}");
                if (before.Current!=stat.Current) summary.Append($"　現值 {Number(before.Current)} → {Number(stat.Current)}");
                summary.AppendLine();
            }
            foreach (var part in chosen) summary.AppendLine(part.Text);
            if (transfer.Space!=ship.Space)
            {
                summary.AppendLine($"艦隊總載量　{ship.Space.Total} → {transfer.Space.Total}　·　貨艙 {ship.Space.Goods} → {transfer.Space.Goods}　·　補給艙 {ship.Space.Total-ship.Space.Goods} → {transfer.Space.Total-transfer.Space.Goods}");
                if (ship.Space.Ratio!=transfer.Space.Ratio)
                    summary.AppendLine($"貨艙分配比例　{ship.Space.Ratio:P2} → {transfer.Space.Ratio:P2}");
            }
            if (transfer.Changes.Any(c=>c.Id==45))
                summary.AppendLine("最低水手數可能已包含來源船「操船輔助」的調整，套用後不會取得這項詞條。");
            summary.Append($"\n{note}\n勾選的基礎值與原始值同步。來源存檔不變。");
            return new(summary.ToString(),transfer.Build,transfer.Verify,CheckSource:transfer.CheckSource);
        }
        return new(this,row,"套用他槽數值","先選同型船或換型，再核對來源槽位與船隻順序。只會寫入目的槽。",form,Prepare,
            compactConfirmation:true);
    }

    private static void AppendModelStats(StringBuilder text,FleetShip ship,FleetShip converted)
    {
        foreach (var stat in converted.Stats.Values.OrderBy(s=>s.Id))
        {
            var old=ship.Stats[stat.Id];
            if (old==stat) continue;
            string name=stat.Id==38 ? "接舷速度（連動）" : stat.Name;
            text.Append($"\n{name}　{Number(old.Base)} → {Number(stat.Base)}");
            if (old.Origin!=old.Base || stat.Origin!=stat.Base)
                text.Append($"　原始值 {Number(old.Origin)} → {Number(stat.Origin)}");
            if (old.Current!=stat.Current) text.Append($"　現值 {Number(old.Current)} → {Number(stat.Current)}");
        }
    }

    private static string ModelSummary(FleetShip ship,FleetShip converted)
    {
        var text=new StringBuilder($"換型　{ship.Type} → {converted.Type}\n船名　{ship.Name} → {converted.Name}");
        if (converted.Type.HasFixedName) text.Append($"（{converted.Type.Category}，名稱固定）");
        text.Append("\n艙室與船裝套用出廠配置，保留目的船詞條。");
        if (ship.Crew!=converted.Crew) text.Append($"\n水手　{ship.Crew} → {converted.Crew} 人");
        if (converted.Crew<converted.Type.MinimumCrew)
            text.Append($"\n水手低於出航所需的 {converted.Type.MinimumCrew} 人，讀檔後請補員。");
        var released=ship.Cabins.Where(c=>c.Id!=103 && c.HeroId!=0).Select(c=>Game.Hero(c.HeroId)).ToArray();
        if (released.Length>0) text.Append($"\n撤任並保留名冊　{string.Join("、",released)}");
        AppendModelStats(text,ship,converted);
        foreach (var cabin in converted.Cabins)
            text.Append($"\n第 {cabin.Position} 艙　{cabin.Name}");
        foreach (var slot in converted.Gear)
            text.Append($"\n出廠船裝　{slot.Name}　{slot.Current.Name}");
        return text.ToString();
    }
}
