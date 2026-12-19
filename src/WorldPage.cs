using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private sealed record WorldKey(string Kind,int Id,int First=0,int Last=0);
    private sealed record WorldItem(WorldKey Key, string Title, string Keywords, Func<FrameworkElement> Show)
    {
        public override string ToString() => $"{Title}　#{Key.Id}";

        internal bool Matches(string query)
        {
            if (query.StartsWith('#')) return Key.Id.ToString(CultureInfo.InvariantCulture) == query[1..];
            return $"{this} {Keywords}".Contains(query,StringComparison.OrdinalIgnoreCase);
        }
    }

    // 載入新 SlotRow（包括同槽重掃與草稿變動）即失效，不保存預覽內容。
    private readonly Dictionary<int,(string Query,WorldKey? Key)> worldSelections = new();
    private int worldGroup, worldSpoilers;
    private bool worldSaved;

    private void WorldPage(SaveFile file)
    {
        var disk = ((Choice)SlotChoice.SelectedItem).Row;
        bool hasDraft = DraftApplies(disk);
        bool staged = hasDraft && !worldSaved;
        if (worldSaved && disk.File!=null) file=disk.File;
        string location = file.Port == 0 ? "海上" : WorldPorts.Name(file.Port);
        if (file.Port==0)
        {
            try { location += $"　海域 #{file.SeaArea}"; }
            catch (InvalidDataException) { location += "　海域未核對"; }
        }
        var source=Badge(staged ? "草稿 · 尚未寫回" : "已存進度");
        var toggle=ActionButton(staged ? "查看已存進度" : "返回草稿",()=>
        {
            worldSaved=!worldSaved;
            Navigate(11);
        },true);
        toggle.IsEnabled=disk.File!=null;
        Heading($"存檔 {file.Slot}　·　{disk.Name}　·　{file.Date}　·　{location}",
            hasDraft ? Split(source,toggle) : source);
        if (Game.Build() != Game.Supported)
        {
            Add(Card(Note("未核對到支援的遊戲版本，暫停此頁的資料關聯與預覽。")));
            return;
        }

        var mode=Menu("劇透層級",new[] { "提示", "詳細條件", "完整流程" });
        mode.SelectedIndex=worldSpoilers;
        var search = new TextBox { Height=40, Padding=new Thickness(10,0,10,0),
            VerticalContentAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(search,"搜尋世界狀態");
        var results = Menu("世界狀態對象",Array.Empty<WorldItem>());
        var detail = new StackPanel();
        var categories = new[] { "酒館人物", "月份提示", "地點" };
        var groups = categories.Select(_ => new List<WorldItem>()).ToArray();
        var issues = new string?[categories.Length];
        var buttons = new List<Button>();
        var title = Note("");
        var summary = LabelText("我的航海世界",18,Dark,true);
        var data = Stack(Split(Stack(summary, Note("本槽遊戲變數與月份提示　·　地點依同版設定列出")),mode));
        var tabs = new Grid { Margin=new Thickness(0,12,0,0) };
        data.Children.Add(tabs);
        Add(Card(data));
        Add(Split(Stack(Note("搜尋名稱、#編號或關鍵字"),search),Stack(title,results),40));
        Add(detail);
        if (staged)
        {
            var changes=Note("",Dark);
            Add(Stack(ActionButton("核對草稿差異",()=>
            {
                try
                {
                    CheckWorldSource(file,disk);
                    changes.Text=WorldDraftChanges(disk,file,SocialName);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    changes.Text="無法核對草稿。"+ex.Message;
                }
            }),changes));
        }
        Add(ActionButton("存檔差異比較",()=>ComparePage(file,disk,staged)));

        SaveFile.SocialState[] states=[];
        Dictionary<int,SaveFile.SocialState>? saved=null;
        try
        {
            states=file.ReadSocialStates().Where(s=>s.Person.Port!=0).ToArray();
            if (staged) saved=disk.File?.ReadSocialStates().ToDictionary(s=>s.Person.Id);
        }
        catch (InvalidDataException ex) { issues[0]="無法核對人物紀錄。" + ex.Message; }
        CalendarSeason[] hints=[];
        DateOnly day=default;
        try
        {
            day=file.ReadCalendar().Day;
            var journal=file.ReadDiscoveryJournal();
            if (journal.Any(e=>e.Category=="未核對") || DiscoveryCatalog.Current.TavernThresholds.Count==0)
                issues[1]="部分資料未核對，僅列已辨識月份。";
            hints=journal.SelectMany(CalendarSeason.Read).Distinct().OrderBy(h=>h.Includes(day) ? day :
                h.Eve(day) ?? DateOnly.MaxValue).ThenBy(h=>h.Id).ToArray();
        }
        catch (InvalidDataException ex) { issues[1]="無法核對月份。" + ex.Message; }

        void Populate()
        {
            foreach (var list in groups) list.Clear();
            foreach (var state in states)
            {
                var p=state.Person;
                string reward="";
                if (worldSpoilers==2 && DiscoveryCatalog.Current.Profile(p.Id) is { Reward: >0 } profile)
                    reward=Items.FirstOrDefault(i=>i.Id==profile.Reward && i.Category is "一般物品" or "藏寶圖")?.Name ?? $"#{profile.Reward}";
                groups[0].Add(new(new("酒館人物",p.Id),$"{SocialName(p.Id)}　·　{WorldPorts.Name(p.Port)}",
                    $"酒館人物 好感度 任務 階段 V01 V02 {reward}",()=>WorldContact(file,state,disk,
                        staged ? saved?.GetValueOrDefault(p.Id) : state,reward)));
            }
            foreach (var h in hints)
            {
                if (worldSpoilers<2 && h.Category=="待調查") continue;
                string name=h.Name;
                string month=h.First==h.Last ? $"{h.First} 月" : $"{h.First}–{h.Last} 月";
                string when=h.Includes(day) ? "本月在提示期間內" :
                    h.Eve(day) is DateOnly eve ? $"建議準備日　{eve:yyyy-MM-dd}" : "下次日期未核對";
                string label=$"{h.Category}　·　{name}　·　{month}";
                groups[1].Add(new(new(h.Category,h.Id,h.First,h.Last),label,when,()=>Card(Stack(LabelText($"{label}  #{h.Id}",16,Dark,true),
                    Line(LabelText(when,16,Teal,true)), Note("來源　本槽日誌與月份條件。其他前置仍待確認，請親自探索。")))));
            }
            foreach (var p in WorldPorts.Locations.Values)
            {
                string category=WorldPorts.Category(p.Kind);
                string facilities=WorldPorts.Facilities(p.Id);
                groups[2].Add(new(new(category,p.Id),$"{p.Name}　·　{category}",facilities,()=>Card(Stack(
                    Split(LabelText($"{p.Name}  #{p.Id}",18,Dark,true),Badge(category)),
                    Line(Note($"設施設定　{facilities}",Dark)),Note("來源　地點資料表。實際開放、停靠與首次事件須另行核對。")))));
            }
        }

        bool filtering=false;
        void Show()
        {
            if (filtering) return;
            detail.Children.Clear();
            if (issues[worldGroup] is string warning) detail.Children.Add(Note(warning,"#A05625"));
            var item=results.SelectedItem as WorldItem;
            worldSelections[worldGroup]=(search.Text,item?.Key ?? worldSelections.GetValueOrDefault(worldGroup).Key);
            detail.Children.Add(item?.Show() ?? Card(Note(results.Items.Count==0 ?
                "沒有符合的紀錄，請更換搜尋條件。" : "請選擇要查閱的對象。")));
        }
        void FilterWorld()
        {
            if (filtering) return;
            filtering=true;
            string query=search.Text.Trim().Normalize(NormalizationForm.FormKC);
            var found=groups[worldGroup].Where(p=>p.Matches(query)).ToArray();
            title.Text=$"{categories[worldGroup]}　·　符合 {found.Length} 筆";
            results.ItemsSource=found;
            var prior=worldSelections.GetValueOrDefault(worldGroup);
            results.SelectedItem=prior.Key!=null ? found.FirstOrDefault(p=>p.Key==prior.Key) :
                found.Length==1 ? found[0] : null;
            filtering=false;
            Show();
        }
        void SelectGroup(int index)
        {
            worldGroup=index;
            for (int i=0;i<buttons.Count;i++)
            {
                buttons[i].Background=Ink(i==index ? Teal : "#EFF5F6");
                buttons[i].Foreground=Ink(i==index ? "#FFFFFF" : Dark);
                buttons[i].Content=$"{categories[i]}　{(issues[i]==null ? groups[i].Count.ToString() : "未核對")}";
            }
            filtering=true;
            search.Text=worldSelections.GetValueOrDefault(index).Query ?? "";
            filtering=false;
            FilterWorld();
        }
        foreach (var (index,label) in categories.Select((name,i)=>(i,name)))
        {
            tabs.ColumnDefinitions.Add(new ColumnDefinition());
            var button=ActionButton(label,()=>SelectGroup(index));
            button.Margin=new Thickness(0,0,index==2 ? 0 : 8,0);
            AutomationProperties.SetName(button,label);
            Grid.SetColumn(button,index);
            tabs.Children.Add(button);
            buttons.Add(button);
        }
        results.SelectionChanged+=(_,_)=>Show();
        search.TextChanged+=(_,_)=>FilterWorld();
        mode.SelectionChanged+=(_,_)=>
        {
            worldSpoilers=mode.SelectedIndex;
            Populate();
            if (worldSpoilers<2 && worldSelections.GetValueOrDefault(1).Key?.Kind=="待調查")
                worldSelections.Remove(1);
            SelectGroup(worldGroup);
        };
        Populate();
        SelectGroup(worldGroup);
    }

    private static void CheckWorldDisk(SlotRow disk)
    {
        if (disk.Snapshot is not { } source || Game.Build()!=Game.Supported ||
            source.Fingerprint!=SlotSnapshot.Open(source.GameDataPath,disk.Slot).Fingerprint)
            throw new InvalidDataException("來源已變動，請重新整理並核對存檔。");
    }

    private void CheckWorldSource(SaveFile file,SlotRow disk)
    {
        if (loading || selected?.File!=file || disk.File==null || disk.Snapshot==null ||
            !Game.Same(folder,disk.Snapshot.GameDataPath) || file.Slot!=disk.Slot ||
            DraftApplies(disk) && draftBase!.Fingerprint!=disk.Snapshot.Fingerprint)
            throw new InvalidDataException("來源已變動，請重新整理並核對存檔。");
        CheckWorldDisk(disk);
    }

    internal static string WorldDraftChanges(SlotRow disk,SaveFile candidate,Func<int,string> personName)
    {
        var diff=WorldDiff.Compare(disk.File!,candidate,personName);
        string summary=string.Join("\n",new[] {
            $"相對已存進度，已辨識差異 {diff.Changes.Length} 項",
            "僅列人物、線索、日期與港口。其他變更請核對草稿總表。"
        }.Concat(diff.Unavailable).Concat(diff.Changes));
        CheckWorldDisk(disk);
        return summary;
    }

    private FrameworkElement WorldContact(SaveFile file, SaveFile.SocialState state,
        SlotRow disk, SaveFile.SocialState? saved, string reward)
    {
        var person = state.Person;
        static string Favor(SaveFile.SocialState s) => s.HasFavor ? $"{s.Person.Favor}" : "0（省略）";
        string favor = Favor(state);
        string limit = state.HasLimit ? $"{person.Limit}" : "未記錄";
        var body = Stack(
            Split(LabelText($"{SocialName(person.Id)}  #{person.Id}",19,Dark,true),
                Badge($"{WorldPorts.Name(person.Port)}  #{person.Port}")),
            Line(Split(LabelText("好感度　·　V01"),LabelText($"{favor} / {limit}",17,Teal,true))),
            Line(Split(LabelText("人物任務　·　V02　唯讀"),LabelText(TavernStageSummary(person) +
                (state.HasStage ? $"（原值 {person.CompletedStages}）" : "（省略，預設 0）"),14,Dark,true))),
            Note("好感達標後仍須親自交談。線索、送禮及獎勵資格須另行確認。"),
            Note("來源　社交紀錄 30　／　欄 1 好感、欄 2 上限、欄 17 已完成階段"));
        if (worldSpoilers>=1)
            body.Children.Add(Note("好感門檻　" + (DiscoveryCatalog.Current.TavernThresholds.Count>0 ?
                string.Join("、",DiscoveryCatalog.Current.TavernThresholds) : "未核對")));
        if (reward.Length>0) body.Children.Add(Note($"設定獎勵　{reward}（不代表已領取）"));
        if (worldSaved)
        {
            body.Children.Add(Note("已存進度僅供對照，請返回草稿後再試算。"));
            return Card(body);
        }
        if (!state.CanSetFavor)
        {
            body.Children.Add(Note("好感欄省略且其他互動紀錄未核對，僅供查閱。","#A05625"));
            return Card(body);
        }
        if (saved == null || saved.Person.Port != person.Port || disk.Index == null ||
            person.Limit <= 0 || person.Favor < 0 || person.Favor > person.Limit)
        {
            body.Children.Add(Note("人物、索引或好感範圍異常，僅供查閱。","#A05625"));
            return Card(body);
        }
        string source = $"已存 {Favor(saved)}　·　草稿 {(DraftApplies(disk) ? favor : "無")}";
        var input = NumberInput("試算好感度",person.Favor);
        var message = Note("",Teal);
        input.TextChanged += (_,_) => message.Text="";
        void Preview()
        {
            try
            {
                if (!TryReadNumber(input,out int value) || value > person.Limit)
                    throw new InvalidDataException($"請輸入 0 至 {person.Limit} 的整數。");
                CheckWorldSource(file,disk);
                // WithFavor 會先以 VerifyFavor 比對全部原始資料及未選人物。試算不送入草稿。
                byte[] bytes = file.WithFavor(person,value);
                var candidate = new SaveFile(bytes,file.Slot);
                var after = candidate.ReadContacts().Single(p => p.Id==person.Id);
                message.Foreground=Ink(Teal);
                string summary=value==person.Favor ? "與目前相同，無變更。" :
                    $"好感度 {person.Favor} → {after.Favor}　·　{TavernStageSummary(after)}（不變）　·　尚未寫入\n" +
                    "此頁僅供試算，不會加入草稿或寫回。線索、贈禮與獎勵不變。跨過門檻可能略過互動，遊戲內效果尚未驗證。";
                if (DraftApplies(disk) && value!=person.Favor)
                    summary+="\n\n草稿與試算合計（未加入草稿）\n"+WorldDraftChanges(disk,candidate,SocialName);
                else CheckWorldDisk(disk);
                message.Text=summary;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                message.Foreground=Ink("#A05625");
                message.Text=ex.Message;
            }
        }
        var cancel = ActionButton("取消預覽",() =>
        {
            input.Text=person.Favor.ToString(CultureInfo.InvariantCulture);
            message.Text="";
        },true);
        body.Children.Add(Line(Split(Stack(LabelText("試算好感度",14,Dark,true),Note(source)),
            Split(input,Split(Primary("預覽修改",Preview),cancel)))));
        body.Children.Add(message);
        return Card(body);
    }
}
