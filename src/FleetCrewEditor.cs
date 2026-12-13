using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor FleetCrewEditor(SlotRow row)
    {
        var file=row.File!;
        var ships=file.ReadFleet();
        var total=ships.Sum(s=>(long)s.Crew);
        var boxes=ships.Select((ship,i)=>NumberInput($"第 {i+1} 艘水手",ship.Crew)).ToArray();
        var morale=new CheckBox { Content="補滿各船士氣",IsChecked=false,VerticalAlignment=VerticalAlignment.Center };
        var balance=LabelText("",16,Teal,true);
        var message=Note("");
        var body=Stack(Split(balance,morale));
        const string scope="保留水手總數、船長、艙室派任、名冊、健康和補給。工資與消耗待遊戲結算。";
        void Refresh()
        {
            long count=0;
            bool valid=true;
            string issue="";
            for (int i=0;i<boxes.Length;i++)
            {
                var ship=ships[i];
                var input=boxes[i];
                if (!TryReadNumber(input,out int n))
                {
                    input.BorderBrush=Ink("#B55227");
                    valid=false;
                    continue;
                }
                count+=n;
                bool outside=n!=ship.Crew && (n<Math.Max(1,ship.Stats[45].Base) || n>ship.Stats[8].Base);
                input.BorderBrush=Ink(outside ? "#B55227" : "#BED2D9");
                if (outside && issue.Length==0) issue=$"第 {i+1} 艘的人數超出可調配範圍。";
            }
            string difference=count==total ? "人數相符" : count<total ?
                $"尚餘 {Number(total-count)} 人" : $"超出 {Number(count-total)} 人";
            balance.Text=valid ? $"已分配 {Number(count)} / {Number(total)} 人　·　{difference}" : "請輸入完整人數";
            balance.Foreground=Ink(valid && count==total && issue.Length==0 ? Teal : "#A55723");
            message.Text=issue;
        }
        for (int i=0;i<ships.Length;i++)
        {
            var ship=ships[i];
            int min=Math.Max(1,ship.Stats[45].Base),max=ship.Stats[8].Base;
            var input=boxes[i];
            input.Width=110;
            input.IsEnabled=FleetCatalog.Types.ContainsKey(ship.ShipId);
            input.TextChanged+=(_,_)=>Refresh();
            var spirit=ship.Stats.GetValueOrDefault(18);
            string info=$"原有 {Number(ship.Crew)} 人　·　可調 {Number(min)}–{Number(max)} 人　·　士氣 {Number(spirit?.Current)} / {Number(spirit?.Base)}";
            if (spirit is not { Current:>=0, Base:>0 })
            {
                morale.IsEnabled=false;
                morale.Content="士氣欄位未核對";
            }
            if (ship.Crew<min || ship.Crew>max) info+="　·　可保持原值";
            var heading=LabelText(ShipName(ship,i),15,Dark,true);
            heading.ToolTip=ship.Type.Tip;
            body.Children.Add(Line(Split(Stack(heading,Note(info)),input)));
        }
        void Assign(int[] proposed)
        {
            for (int i=0;i<boxes.Length;i++) boxes[i].Text=proposed[i].ToString(CultureInfo.InvariantCulture);
            Refresh();
        }
        void Supply()
        {
            // 只用原配置計算。先處理船序較前的缺員船，由有餘額的船依序調出。
            int[] proposed=ships.Select(s=>s.Crew).ToArray();
            for (int i=0;i<ships.Length;i++)
            {
                int minimum=Math.Max(1,ships[i].Stats[45].Base);
                if (proposed[i]>=minimum) continue;
                if (!boxes[i].IsEnabled || minimum>ships[i].Stats[8].Base)
                {
                    message.Text=$"第 {i+1} 艘無法核對最低人數，保留目前輸入。";
                    return;
                }
                for (int j=0;j<ships.Length && proposed[i]<minimum;j++)
                {
                    if (!boxes[j].IsEnabled || proposed[j]>ships[j].Stats[8].Base) continue;
                    int extra=proposed[j]-Math.Max(1,ships[j].Stats[45].Base);
                    if (extra<=0) continue;
                    int transfer=Math.Min(extra,minimum-proposed[i]);
                    proposed[i]+=transfer;
                    proposed[j]-=transfer;
                }
                if (proposed[i]<minimum)
                {
                    message.Text="全隊可調動人數不足，保留目前輸入。";
                    return;
                }
            }
            Assign(proposed);
        }
        var supply=ActionButton("補足缺員",Supply,true);
        supply.IsEnabled=ships.Any(s=>s.Crew<Math.Max(1,s.Stats[45].Base));
        body.Children.Add(Line(Split(supply,ActionButton("重設人數",()=>Assign(ships.Select(s=>s.Crew).ToArray()),true))));
        body.Children.Add(Note("「補足缺員」從原始人數重新分配，依船序調出超過最低需求的人數，補到各船最低人數。"));
        body.Children.Add(message);
        Refresh();
        SavePlan Prepare()
        {
            var crew=ships.Select((s,i)=>(s.Guid,Value:ReadNumber(boxes[i],$"第 {i+1} 艘水手"))).ToDictionary(v=>v.Guid,v=>v.Value);
            bool fill=morale.IsChecked==true;
            var count=crew.Sum(p=>(long)p.Value);
            if (total!=count) throw new InvalidDataException($"全隊水手總數必須保持 {Number(total)} 人，目前為 {Number(count)} 人。");
            var summary=new StringBuilder($"水手總數　{Number(total)} → {Number(count)} 人\n{scope}\n");
            for (int i=0;i<ships.Length;i++)
            {
                var ship=ships[i];
                var stat=ship.Stats.GetValueOrDefault(18);
                var next=fill && stat!=null && stat.Current<stat.Base ? stat.Base : stat?.Current;
                summary.Append($"\n{ShipName(ship,i)}　·　識別碼 {ship.Guid}\n水手 {Number(ship.Crew)} → {Number(crew[ship.Guid])} 人　·　士氣 {Number(stat?.Current)} → {Number(next)}\n");
            }
            return new(summary.ToString(),()=>file.WithFleetCrew(crew,fill),data=>file.VerifyFleetCrew(data,crew,fill));
        }
        return new(this,row,"分配水手與士氣",scope,Card(body),Prepare,855,675);
    }
}
