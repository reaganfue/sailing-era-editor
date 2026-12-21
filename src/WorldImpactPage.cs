using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static IEnumerable<int> TrialBooks(WorldCatalog catalog,StoryNode node)
    {
        var keys=new HashSet<StoryNode>{node};
        if (node.IsGoal || node.Kind is "條件" or "選項")
            foreach (var e in catalog.Graph.Facts(node).Where(e=>!e.Candidate)) keys.Add(e.To);
        return DiscoveryCatalog.Current.Books.Where(b=>keys.Contains(new("書籍",b.Id)) ||
            b.ClueId>0 && keys.Contains(new("線索",b.ClueId)) ||
            b.DiscoveryId>0 && keys.Contains(new("發現物",b.DiscoveryId))).Select(b=>b.Id);
    }

    private FrameworkElement StockTrialCard(SaveFile file,SlotRow disk,WorldCatalog catalog,int id)
    {
        bool cargo=SaveFile.CargoCategory(id)!="";
        var held=catalog.Progress.Stock.GetValueOrDefault(id);
        long current=cargo?held?.Cargo??0:held?.Bag??0;
        if (worldSaved || catalog.Progress.Errors.ContainsKey(AtlasKind.Item) ||
            (cargo?catalog.Progress.CargoError:catalog.Progress.BagError)!=null || current is <0 or >int.MaxValue)
            return Card(Note(worldSaved?"請返回草稿後再試算。":"目前庫存未核對，不做試算。"));
        var input=NumberInput($"試算物品 {id}",(int)current);
        var detail=Note("",Dark);
        input.TextChanged+=(_,_)=>detail.Text="";
        void Show()
        {
            try
            {
                if (!TryReadNumber(input,out int value)) throw new InvalidDataException("請輸入非負整數。");
                CheckWorldSource(file,disk);
                string summary=catalog.StockImpact(id,value);
                CheckWorldSource(file,disk);
                detail.Text=summary;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                detail.Text=ex.Message;
            }
        }
        var cancel=ActionButton("清除試算",()=>{input.Text=current.ToString();detail.Text="";},true);
        return Card(Stack(Note($"預計{(cargo?"船艙":"背包")}數量　·　{catalog.Caption(new("物品",id))}　·　目前 {current}",Teal),
            Line(Split(input,Split(Primary($"試算持有量 #{id}",Show),cancel))),detail));
    }

    private FrameworkElement ReadingTrialCard(SaveFile file,SlotRow disk,WorldCatalog catalog,ReadingBook book,Lazy<DiscoveryEntry[]> readings)
    {
        var entry=readings.Value.SingleOrDefault(b=>b.Id==book.Id);
        var block=Stack(Split(LabelText($"{book.Name}　#{book.Id}",17,Dark,true),Badge(entry?.State??"未核對")),
            Line(Note("自然準備　·　"+book.School+"　先確認學院開放，再由同一位同行隊員學習語言、提升所缺能力並親自閱讀。",Teal)),
            Line(Note(string.Join("　／　",book.Terms.Select(t=>t.Name)))));
        if (worldSaved || entry==null || disk.Index==null)
        {
            block.Children.Add(Note(worldSaved?"請返回草稿後再試算。":"索引或閱讀紀錄未核對，暫停試算。"));
            return Card(block);
        }
        BookReader[] readers;
        try { readers=BookReader.ForBook(file,book); }
        catch (InvalidDataException ex) {block.Children.Add(Note(ex.Message));return Card(block);}
        var menu=Menu("試算隊員",readers);
        var fields=new StackPanel();
        var result=new StackPanel();
        var selectedFields=new Dictionary<ReadingTarget,CheckBox>();
        void Reset()
        {
            fields.Children.Clear();
            selectedFields.Clear();
            result.Children.Clear();
            if (menu.SelectedItem is not BookReader reader) return;
            foreach (var target in reader.Targets)
            {
                if (!target.Selectable || target.Type==2 && reader.Role.Skills.Single(s=>s.Id==target.Id).Omitted)
                {
                    fields.Children.Add(Note(target.Selectable?"技能欄位省略，僅供核對。":target.Text));
                    continue;
                }
                var box=new CheckBox {Content=target.Text,Margin=new Thickness(0,5,0,5)};
                AutomationProperties.SetName(box,"試算"+target.Label);
                box.Checked+=(_,_)=>result.Children.Clear();
                box.Unchecked+=(_,_)=>result.Children.Clear();
                fields.Children.Add(box);
                selectedFields.Add(target,box);
            }
        }
        menu.SelectionChanged+=(_,_)=>Reset();
        void Preview()
        {
            result.Children.Clear();
            try
            {
                CheckWorldSource(file,disk);
                if (menu.SelectedItem is not BookReader reader) throw new InvalidDataException("請先選擇一位同行隊員。");
                var selected=selectedFields.Where(p=>p.Value.IsChecked==true).Select(p=>p.Key).ToArray();
                var keys=selected.Select(ReadingKey).ToArray();
                var plan=PrepareReadingTrial(file,book.Id,reader.Role.Id,keys,catalog);
                var saved=DraftApplies(disk)?new WorldMember(disk.File!.ReadRoles().Single(r=>r.Id==reader.Role.Id),
                    disk.File.ReadRoleLanguages().Single(r=>r.RoleId==reader.Role.Id)):null;
                CheckWorldSource(file,disk);
                result.Children.Add(Line(LabelText("連動影響　·　未寫入",16,Teal,true)));
                var scope=entry.UnreadWithoutClue ? WorldGate.Reading(Game.Build(),file.Hero,book.Id,reader,selected) : null;
                string label=keys[0] switch
                {
                    {Kind:"技能",Id:116}=>"地理 #116",
                    {Kind:"語言",Id:11}=>"拉丁語 #11",
                    var key=>key.ToString()
                };
                result.Children.Add(Note(selected.Length==1?WorldGate.Explain(scope,label,"遊戲內閱讀",saved!=null):
                    "複選僅供試算，請分別勾選一項核對。此頁尚未開放直接套用。","#A05625"));
                if (book.Id==70001 && reader.Role.Id==131)
                    result.Children.Add(Note("既有入口　發現與任務 → 閱讀找線索 → 準備閱讀。可另行選人核對。"));
                if (saved!=null) result.Children.Add(Note("已存　"+saved.ReadingStatus(book)+"\n草稿與試算合計（未加入草稿）\n"+DraftSummary()));
                if (scope!=null) OfferSingle(result,file,disk,scope,plan.Build());
                result.Children.Add(Line(Note(plan.Summary,Dark)));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                result.Children.Add(Note(ex.Message,"#A05625"));
            }
        }
        block.Children.Add(Line(Split(Note("同行隊員"),menu,25)));
        block.Children.Add(Line(fields));
        block.Children.Add(Line(Split(Primary("查看準備差異",Preview),ActionButton("取消試算",Reset,true))));
        block.Children.Add(Note("試算不改草稿或存檔。取消即可撤下結果，重新選人會清空勾選。"));
        block.Children.Add(result);
        return Card(block);
    }
}
