using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor JournalFlagEditor(SlotRow row)
    {
        var file=row.File!;
        var flags=file.ReadJournalFlags();
        const string note="只清除勾選的圖鑑新提示。保留閱讀、線索、登錄、領獎、停靠和航線啟用紀錄。";
        if (flags.Length==0)
            return new(this,row,"圖鑑新提示",note,Card(Note("目前沒有可核對的新提示。",Dark)),null);
        var categories=Menu("圖鑑新提示類別",flags.Select(f=>f.Category).Distinct().Prepend("全部類別").ToArray());
        categories.SelectedIndex=0;
        var search=new TextBox { Padding=new Thickness(8,5,8,5),VerticalContentAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(search,"圖鑑名稱或編號");
        var count=Note("",Dark);
        var list=new System.Windows.Controls.Primitives.UniformGrid { Columns=2 };
        var choices=flags.ToDictionary(f=>f,f=>
        {
            string text=$"{f.Category}　{f.Name}  #{f.Id}";
            var box=new CheckBox {Content=Note(text,Dark),Margin=new Thickness(3,6,8,6)};
            AutomationProperties.SetName(box,text);
            list.Children.Add(box);
            return box;
        });
        bool updating=false;
        void Count()
        {
            if (updating) return;
            int shown=0,selected=0,hidden=0;
            foreach (var box in choices.Values)
            {
                if (box.Visibility==Visibility.Visible) shown++;
                if (box.IsChecked!=true) continue;
                selected++;
                if (box.Visibility!=Visibility.Visible) hidden++;
            }
            count.Text=$"顯示 {shown} / {flags.Length} 筆　·　已選 {selected} 筆"+
                (hidden==0 ? "" : $"，含篩選外 {hidden} 筆");
        }
        void Update()
        {
            string query=Query(search.Text);
            foreach (var (item,box) in choices)
                box.Visibility=(categories.SelectedIndex==0 || item.Category==categories.SelectedItem as string) &&
                    (item.Name.Contains(query,StringComparison.OrdinalIgnoreCase) || item.Id.ToString().Contains(query)) ?
                    Visibility.Visible : Visibility.Collapsed;
            Count();
        }
        void Mark(bool select)
        {
            updating=true;
            foreach (var box in choices.Values)
                if (!select || box.Visibility==Visibility.Visible) box.IsChecked=select;
            updating=false;
            Count();
        }
        foreach (var box in choices.Values)
        {
            box.Checked+=(_,_)=>Count();
            box.Unchecked+=(_,_)=>Count();
        }
        categories.SelectionChanged+=(_,_)=>Update();
        search.TextChanged+=(_,_)=>Update();
        Update();
        var form=Card(Stack(LabelText("依類別、名稱或編號篩選",15,Teal,true),
            Line(Split(categories,search,30,8)),Line(Split(count,Split(
                ActionButton("全選篩選結果",()=>Mark(true),true),ActionButton("取消全部勾選",()=>Mark(false),true),gap:6))),
            Note("切換篩選會保留勾選。未登錄的發現物與尚未核對的項目不列入。"),list));
        SavePlan Prepare()
        {
            var selected=choices.Where(p=>p.Value.IsChecked==true).Select(p=>p.Key).ToArray();
            if (selected.Length==0) throw new InvalidDataException("請先勾選要清除的新提示。");
            var summary=new StringBuilder($"圖鑑新提示　{flags.Length} → {flags.Length-selected.Length} 筆\n{note}\n");
            foreach (var group in selected.GroupBy(f=>f.Category))
            {
                summary.AppendLine($"\n{group.Key}　{group.Count()} 筆　·　新提示 → 已閱");
                foreach (var item in group) summary.AppendLine($"{item.Name}  #{item.Id}");
            }
            return new(summary.ToString(),()=>file.WithJournalFlags(selected),bytes=>file.VerifyJournalFlags(bytes,selected));
        }
        return new(this,row,"圖鑑新提示",note,form,Prepare);
    }
}
