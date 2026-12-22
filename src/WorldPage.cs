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
        internal TaskChoice? Task { get; init; }
        internal ResearchEntry? Finding { get; init; }
        internal Advice? Advice { get; init; }
        internal string? Acquired { get; init; }
        internal string? Subtype { get; init; }
        internal string? Rule { get; init; }
        public override string ToString() => Key.Id==0 ? Title : $"{Title}　#{Key.Id}"+(Acquired==null?"":"　·　"+Acquired);

        internal bool Matches(string query)
        {
            if (query.StartsWith('#')) return Key.Id.ToString(CultureInfo.InvariantCulture) == query[1..] ||
                Task is {Route:null,VisibleGoalIds:null} && WorldCatalog.ArchiveFor(Task.Definition,2)
                    .Any(g=>g.Id.ToString(CultureInfo.InvariantCulture)==query[1..]) ||
                Finding?.Origins.Any(o=>o.Id>0 && o.Id.ToString(CultureInfo.InvariantCulture)==query[1..])==true ||
                (Key.Kind is "V06" or "V07" || Task?.Route!=null) && Key.First.ToString(CultureInfo.InvariantCulture)==query[1..];
            return $"{this} {Keywords}".Contains(query,StringComparison.OrdinalIgnoreCase) ||
                Task?.SearchNames.Contains(query,StringComparison.OrdinalIgnoreCase)==true;
        }
    }

    // 載入新 SlotRow（包括同槽重掃與草稿變動）即失效，不保存預覽內容。
    private readonly Dictionary<int,(string Query,WorldKey? Key)> worldSelections = new();
    private readonly Dictionary<int,int> worldSubpages = new();
    private const int Voyage=23,Research=22,TrialPage=21,Guide=20,WorldPeople=0,Months=1,Places=2,ActiveTasks=3,DoneTasks=4,Variables=5,Treasures=6,Review=7;
    private const int AtlasItems=8,AtlasMaps=9,AtlasTreasures=10,AtlasWrecks=11,AtlasDiscoveries=12,AtlasClues=13,AtlasChart=14;
    private const int TreasureOrigins=24;
    private int worldGroup=TaskQuery, worldSpoilers;
    private bool worldSaved;

    private static string EventFlags(WorldEvent e,int level)
    {
        var lines=new List<string>();
        for (int i=0;i<e.Flags.Length;i++)
        {
            var values=e.Flags[i];
            lines.Add($"第 {i+1} 組　原始標記　{string.Join(" ／ ",values)}");
            if (level>0 && e.Definition is { } def)
                for (int j=0;j<values.Length;j++)
                    lines.Add($"　項 {j+1}　[{values[j]}]　{def.Groups[i][j]}");
        }
        if (level==2 && e.Definition is { } d)
            lines.Add($"後續動作　{d.Name}\n{d.Action}");
        return string.Join("\n",lines);
    }

    private static FrameworkElement WorldTaskCard(DiscoveryEntry entry,int level,StoryTask? definition)
    {
        var task=entry.TaskData!;
        string deadline=task.DaysLeft is int days ? $"紀錄剩餘 {days} 日，結算時點待確認" : "期限未記錄";
        string tracking=task.Tracking==entry.Id ? "追蹤中　·　" : "";
        var body=Stack(Split(LabelText($"{entry.Name}　#{entry.Id}",17,Dark,true),Badge(entry.Category)),
            Line(Note($"{tracking}目標組 {task.Group}　·　{definition?.Category??"未分類"}　{definition?.RoleLabel}",Teal)),
            Note(deadline,Dark));
        if (level>0) body.Children.Add(Line(Note(entry.Detail,Dark)));
        else body.Children.Add(Note("選擇「詳細條件」可展開本槽已啟用與已完成的目標。"));
        body.Children.Add(Note("來源　任務簿 · 根欄 11。類別依任務設定，缺少唯一對應時保留未分類。"));
        return Card(body);
    }

    private static FrameworkElement WorldVariableCard(WorldVariable v,int level,WorldCatalog catalog)
    {
        string raw=v.Original?.ToString() ?? (v.Code is "V01" or "V02" ? "省略，預設 0" : "欄位省略");
        if (v.Code=="V08" && v.Original==null) raw="背包未核對";
        if (v is {Code:"V10",Kind:0}) raw="圖鑑區域 "+(v.Original?.ToString()??"未核對");
        string state=v.Code switch
        {
            "V02"=>"　·　"+TavernStageSummary(catalog.People.Single(s=>s.Person.Id==v.Id).Person),
            "V04"=>v.Original==1 ? "　·　未讀" : "　·　已讀",
            "V03" when v.Original is null or 0=>"　·　未指定追蹤",
            _=>""
        };
        string subject=v.Code=="V03" ? v.Owner : $"{v.Owner}　#{v.Id}";
        var body=Stack(Split(LabelText($"{v.Code}　{v.Name}",17,Dark,true),Badge("唯讀")),
            Line(Note($"持有對象　{subject}",Dark)),
            Note(v.Visible(level)),Note($"來源　{v.Source}"));
        if (v.Event is { } item)
        {
            body.Children.Add(Line(Note(EventFlags(item,level),Dark)));
            if (level==0) body.Children.Add(Note("切換到「詳細條件」可查各項的中文說明與參數。"));
        }
        else body.Children.Add(Line(LabelText($"原值　{raw}{state}",16,Teal,true)));
        return Card(body);
    }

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
        DateOnly? date;
        try { date=file.WorldClock().Day; }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException) { date=null; }
        string dateText=date.HasValue ? file.Date : "日期未核對";
        bool supported=Game.Build()==Game.Supported;
        const string savedSource="已存進度", draftSource="草稿 · 尚未寫回", liveSource="遊戲當局";
        string activeSource=staged?draftSource:savedSource;
        var sources=Menu("資料來源",supported
            ? hasDraft ? new[]{savedSource,draftSource,liveSource} : new[]{savedSource,liveSource}
            : hasDraft ? new[]{savedSource,draftSource} : new[]{savedSource});
        sources.SelectedItem=activeSource;
        var mode=Menu("劇透層級",new[] { "提示", "詳細條件", "完整流程" });
        mode.SelectedIndex=worldSpoilers;
        mode.IsEnabled=supported;
        sources.SelectionChanged+=(_,_)=>
        {
            if (Equals(sources.SelectedItem,activeSource)) return;
            if (Equals(sources.SelectedItem,liveSource))
            {
                sources.SelectedItem=activeSource;
                OpenLiveGuide();
                return;
            }
            worldSaved=Equals(sources.SelectedItem,savedSource);
            Navigate(11);
        };
        var version=VersionGuideButton();
        var sourcePanel=Split(sources,mode,54,5);
        var sourceTools=new WrapPanel();
        if (staged) sourceTools.Children.Add(version);
        Heading($"存檔 {file.Slot}　·　{RoleNames.Hero(file.Hero)}　·　{dateText}　·　{location}",
            staged ? sourcePanel : Split(sourcePanel,version,0,5));
        if (staged)
        {
            var changes=Note("",Dark);
            sourceTools.Children.Add(ActionButton("核對草稿差異",()=>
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
            },true));
            Add(Stack(sourceTools,changes),5);
        }
        if (!supported)
        {
            Add(Card(Note("未核對到支援的遊戲版本，暫停此頁的資料關聯與預覽。")));
            return;
        }

        var search = new TextBox { Height=40, Padding=new Thickness(10,0,10,0),
            VerticalContentAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(search,"搜尋世界狀態");
        var results = Menu("世界狀態對象",Array.Empty<WorldItem>());
        var detail = new StackPanel();
        var catalog=new WorldCatalog(file,SocialName);
        var atlas=DiscoveryCatalog.Current.Atlas;
        var readings=new Lazy<DiscoveryEntry[]>(()=>ReadingEntries(file));
        var trail=new Stack<(int Group,string Query,WorldKey? Key,double Offset,Action? Restore)>();
        var walks=new Dictionary<(int,WorldKey),StoryWalk>();
        bool atlasPage(int index)=>index is >=AtlasItems and <=AtlasChart or Treasures or TreasureOrigins;
        var categories = new[] { "酒館人物", "月份提示", "地點", "進行中任務", "已完成任務",
            "中文變數目錄", "藏寶線索", "尚未收錄的變數與事件",
            "物品來源","藏寶圖","寶物","沉船","探索發現","線索目錄","世界地圖","人物名錄","主角與夥伴","日期與期限",
            "任務與分支","事件條件","個人化攻略","修改與影響試算","變數候選","下一站與航程","生成與掉落" };
        var pages=new (string Title,int[] Groups)[] {
            ("任務攻略",[TaskQuery,ActiveTasks,DoneTasks,Guide]),
            ("人物與夥伴",[Companions,Persons,WorldPeople]),
            ("大地圖與尋寶",[Treasures,Places,AtlasChart,AtlasClues,AtlasMaps,AtlasTreasures,AtlasWrecks,AtlasDiscoveries,AtlasItems,TreasureOrigins]),
            ("行程與期限",[Schedule,Months,Voyage]),
            ("變數與查證",[Variables,StoryEvents,TrialPage,Review,Research])
        };
        var groups = categories.Select(_ => new List<WorldItem>()).ToArray();
        int[] atlasGroups=pages[2].Groups;
        var atlasKind=Menu("尋寶類別",atlasGroups.Select(i=>categories[i]).ToArray());
        var scope=Menu("查詢範圍",Array.Empty<string>());
        scope.Margin=new Thickness(0,6,0,0);
        var atlasType=Menu("細分類別",Array.Empty<string>());
        var acquired=Menu("取得狀態",new[]{"全部","已取得","未取得","未核對"});
        var spawnRule=Menu("生成規則",Array.Empty<string>());
        var ruleField=Stack(Note("生成規則"),spawnRule);
        var atlasSettings=new Dictionary<int,(string? Type,int State,string? Rule)>();
        var typeField=Stack(Note("細分類別"),atlasType);
        var acquiredField=Stack(Note("取得狀態"),acquired);
        var atlasMenu=new System.Windows.Controls.Primitives.UniformGrid {Columns=2};
        foreach (var field in new[]{Stack(Note("尋寶類別"),atlasKind),typeField,acquiredField,ruleField})
        {
            field.Margin=new Thickness(0,0,6,0);
            atlasMenu.Children.Add(field);
        }
        var basis=Note("");
        var atlasFilters=Stack(atlasMenu,basis);
        var issues = new string?[categories.Length];
        var pageButtons = new List<Button>();
        var title = Note("");
        var summary = LabelText("我的航海世界",18,Dark,true);
        var overview=Note("");
        var data = Stack(summary,overview);
        var tabs = new Grid { Margin=new Thickness(0,12,0,0) };

        var compact=Menu("工作區",pages.Select(page=>page.Title).ToArray());
        var workspaces=Stack(tabs,compact);
        compact.Visibility=Visibility.Collapsed;
        workspaces.SizeChanged+=(_,e)=>
        {
            bool narrow=e.NewSize.Width<500;
            tabs.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            compact.Visibility=narrow?Visibility.Visible:Visibility.Collapsed;
        };
        data.Children.Add(workspaces);
        data.Children.Add(scope);
        Add(Card(data,14));
        var coverage=Note("");
        Add(coverage,8);
        bool filtering=false;
        var openedQuests=new Dictionary<int,WorldKey>();
        var questView=new QuestView();
        var branches=new List<WorldItem>();
        var taskMenu=new TaskMenu(groups[TaskQuery],branches);
        var pathTools=new StackPanel();
        FrameworkElement? pathView=null, voyageView=null;
        Add(pathTools,8);
        Add(taskMenu.Panel,8);
        var membership=Menu("夥伴入隊狀態",JoinStates);
        var roster=Menu("夥伴名冊狀態",RosterStates);
        membership.SelectedIndex=roster.SelectedIndex=0;
        var crewFilters=Split(Stack(Note("入隊狀態"),membership),Stack(Note("名冊狀態"),roster),50);
        Add(crewFilters,8);
        Add(atlasFilters,8);

        var question=Menu("攻略問題",WorldCatalog.Questions);
        var period=Menu("天數範圍",new[]{"7 日內","30 日內","90 日內"});
        question.SelectedIndex=0;
        period.SelectedIndex=1;
        var questions=Split(Stack(Note("想查什麼"),question),Stack(Note("期限"),period),68);
        Add(questions,8);
        void Answers()
        {
            var rows=groups[Guide];
            rows.Clear();
            period.IsEnabled=question.SelectedIndex==4;
            issues[Guide]=catalog.Scanned["任務"]==null || catalog.Scanned["分支與目標"]==null?
                "部分進度未核對，以下僅列可讀來源。":null;
            if (question.SelectedIndex==4 && catalog.Scanned["任務期限"]==null)
                issues[Guide]="期限未核對，僅列可讀來源。";
            if (question.SelectedIndex==2 && catalog.Scanned["持有角色"]==null)
                issues[Guide]="名冊未核對，不能判斷未招募。";
            int serial=0;
            foreach (var answer in catalog.Answers(question.SelectedIndex,worldSpoilers,new[]{7,30,90}[period.SelectedIndex]))
            {
                var id=answer.Node?.Id??answer.Resource?.Id??0;
                rows.Add(new(new("攻略",id,question.SelectedIndex,serial++),answer.Title,answer.Detail,()=>
                {
                    var block=Stack(LabelText(answer.Title,16,Dark,true),Note(answer.Detail,Dark));
                    if (answer.Resource is { } k)
                        block.Children.Add(ActionButton("核對來源與位置",()=>FollowAtlas(k,false)));
                    block.Children.Add(Note("依本次進度判讀。實際行動後重掃，再核對任務簿與變數。",Teal));
                    return Card(block);
                }){Advice=answer});
            }
        }
        var kindMenu=Menu("查證類別",new[]{"全部","引用待查","未掛接","跨表同號","語意待驗","欄位錯長","本槽查漏"});
        var researchFilter=Stack(Note("查證類別"),kindMenu);
        Add(researchFilter,8);
        var placeholder=Note("",Teal);
        var lookup=Split(Stack(Note("搜尋名稱、#編號或關鍵字"),search),Stack(title,QuestSelector(results,placeholder)),40);
        Add(lookup,8);
        Add(detail);
        var compare=ActionButton("存檔差異比較",()=>ComparePage(file,disk,staged));
        Add(compare);
        var states=catalog.People;
        Dictionary<int,SaveFile.SocialState>? saved=null;
        try
        {
            if (staged) saved=disk.File?.ReadSocialStates().ToDictionary(s=>s.Person.Id);
        }
        catch (InvalidDataException ex) { issues[WorldPeople]="無法核對人物紀錄。" + ex.Message; }
        CalendarSeason[] hints=[];
        var day=date.GetValueOrDefault();
        if (date.HasValue)
        {
            var journal=catalog.Journal;
            if (journal.Any(e=>e.Category=="未核對") || DiscoveryCatalog.Current.TavernThresholds.Count==0)
                issues[Months]="部分資料未核對，僅列已辨識月份。";
            hints=journal.SelectMany(CalendarSeason.Read).Distinct().OrderBy(h=>h.Includes(day) ? day :
                h.Eve(day) ?? DateOnly.MaxValue).ThenBy(h=>h.Id).ToArray();
        }
        else issues[Months]="日期未核對，無法計算月份提示。";
        if (catalog.Scanned["任務"]==null) issues[ActiveTasks]=issues[DoneTasks]="任務紀錄無法核對，請查看「變數與查證」。";
        if (catalog.Local==null || issues[ActiveTasks]!=null || DiscoveryCatalog.Current.Stories.TaskError!=null)
            issues[TaskQuery]=issues[ActiveTasks]??"部分任務資料未核對，僅列可讀來源。";
        if (catalog.Scanned["行會受理"]==null)
            foreach (int g in new[]{ActiveTasks,TaskQuery}) issues[g]+="行會受理紀錄未核對，僅列可讀來源。";
        if (catalog.Scanned["酒館人物"]==null) issues[WorldPeople]="人物紀錄無法核對，請查看「變數與查證」。";
        issues[Persons]=issues[Companions]=DiscoveryCatalog.Current.Locations.PeopleError;
        if (catalog.Scanned["港口圖鑑"]==null) issues[Places]="圖鑑拒讀，僅可查設定。";
        if (!date.HasValue || catalog.Scanned["任務期限"]==null || CalendarEventCatalog.Current==null)
            issues[Schedule]="部分日期、期限或事件未核對。";
        if (catalog.Scanned["藏寶線索"]==null) issues[Treasures]="藏寶線索無法核對，請查看「變數與查證」。";
        if (catalog.Scanned.Values.Any(v=>v==null)) issues[Variables]="有來源拒讀，僅列可核對的變數。";
        if (!atlas.Loaded)
            for (int g=AtlasItems;g<=AtlasChart;g++) issues[g]="同版大地圖資料拒讀，請核對遊戲安裝。";

        void FollowAtlas(AtlasKey key,bool chart)
        {
            var prior=worldSelections[worldGroup];
            int page=chart?AtlasChart:AtlasGroup(key.Kind);
            bool hadQuery=worldSelections.TryGetValue(page,out var query);
            bool hadFilter=atlasSettings.TryGetValue(page,out var settings);
            trail.Push((worldGroup,prior.Query,prior.Key,Viewport.VerticalOffset,()=>
            {
                if (hadQuery) worldSelections[page]=query;
                else worldSelections.Remove(page);
                if (hadFilter) atlasSettings[page]=settings;
                else atlasSettings.Remove(page);
            }));
            atlasSettings.Remove(page);
            int previous=worldSubpages.GetValueOrDefault(2,Treasures);
            worldSelections[page]=($"#{key.Id}",new(key.Kind.ToString(),key.Id));
            SelectGroup(page);
            worldSubpages[2]=previous;
        }
        void FollowPerson(int id)
        {
            var prior=worldSelections[worldGroup];
            trail.Push((worldGroup,prior.Query,prior.Key,Viewport.VerticalOffset,null));
            worldSelections[Persons]=($"#{id}",new("Role",id));
            SelectGroup(Persons);
        }
        void FollowTask(int id)
        {
            var target=groups[TaskQuery].SingleOrDefault(i=>i.Task?.Definition is {Dynamic:false} t && t.Id==id);
            if (target?.Task?.Definition is not { } task || !ReferenceEquals(catalog.ResolveTask(id),task))
            {
                detail.Children.Add(Note("這項任務尚未公開，或任務實例無法唯一核對。"));
                return;
            }
            // 留在原人物的查詢範圍，不重設玩家另頁的任務篩選與選取。
            double offset=Viewport.VerticalOffset;
            void Return()
            {
                Show();
                Viewport.UpdateLayout();
                Viewport.ScrollToVerticalOffset(offset);
            }
            detail.Children.Clear();
            detail.Children.Add(QuestSop(catalog,StoryNode.Task(task),target,worldSpoilers,Return,new(),returnLabel:"返回人物"));
            detail.BringIntoView();
        }
        void Back()
        {
            var prior=trail.Pop();
            prior.Restore?.Invoke();
            worldSelections[prior.Group]=(prior.Query,prior.Key);
            SelectGroup(prior.Group);
            Viewport.ScrollToVerticalOffset(prior.Offset);
        }

        FrameworkElement FindingCard(ResearchEntry row)
        {
            var body=Stack(LabelText($"{row.Group}　·　{row.Key.Kind}",16,Dark,true),
                Note(row.Key.Token!=""?row.Key.Token:row.Key.Id>0?$"#{row.Key.Id}":"來源未核對",Teal),
                Line(Note(row.Detail,Dark)),Note(catalog.Proof(row),Teal),Note("僅供查證　·　不會加入正式變數或套用變更。"),
                Note("下一步　"+row.Next,Teal));
            if (row.Links.Length>0) body.Children.Add(Line(Note(row.Sources,Dark)));
            foreach (var o in row.Origins)
            {
                if (!DiscoveryCatalog.Current.Stories.Events.ContainsKey((o.Kind,o.Id)))
                {
                    if (o==row.Key) continue;
                    var list=Stack(Note(string.Join("\n",catalog.Graph.Out(o).Select(edge=>
                        $"{edge.Label}　位置 {edge.Ordinal}　→　{edge.To}　{edge.Evidence}")),Dark));
                    list.Visibility=Visibility.Collapsed;
                    body.Children.Add(ActionButton($"回查{o}",()=>
                        list.Visibility=list.IsVisible?Visibility.Collapsed:Visibility.Visible));
                    body.Children.Add(list);
                    continue;
                }
                body.Children.Add(ActionButton($"回查{o.Kind} #{o.Id}",()=>
                {
                    var prior=worldSelections[Research];
                    trail.Push((Research,prior.Query,prior.Key,Viewport.VerticalOffset,null));
                    worldSelections[StoryEvents]=($"#{o.Id}",new(o.Kind,o.Id));
                    SelectGroup(StoryEvents);
                }));
            }
            return Card(body);
        }

        void Populate()
        {
            foreach (var list in groups) list.Clear();
            issues[TrialPage]=worldSpoilers<2?"請切換至「完整流程」後再選擇目標。":null;
            if (worldSpoilers==2)
                foreach (var book in DiscoveryCatalog.Current.Books)
                    groups[TrialPage].Add(new(new("書籍",book.Id),$"閱讀　·　{book.Name}",
                        book.School+" "+string.Join("、",book.Terms.Select(t=>t.Name)),
                        ()=>ReadingTrialCard(file,disk,catalog,book,readings)));
            string Rule(TreasureSource source)=>source is {Rule:"可重複",TreasureId:>0}?"可重複事件（有寶物）":source.Rule;
            var sourceRules=atlas.TreasureSources.Where(s=>s.TreasureId>0)
                .GroupBy(s=>s.TreasureId).ToDictionary(g=>g.Key,g=>string.Join("、",g.Select(Rule).Distinct()));
            foreach (var e in atlas.Entries.Values)
            {
                var key=e.Key;
                var item=new WorldItem(new(key.Kind.ToString(),key.Id),
                    $"{(e.Name==""?"缺名":e.Name)} · {e.Category}",AtlasSearch(atlas,e,catalog,worldSpoilers),
                    ()=>AtlasCard(atlas,e,catalog,readings,worldSpoilers,worldGroup==AtlasChart,FollowAtlas))
                    {Acquired=catalog.Acquisition(key),Subtype=key.Kind==AtlasKind.Treasure?TreasureGroup(e):e.Category,
                        Rule=key.Kind==AtlasKind.Treasure && worldSpoilers==2?sourceRules.GetValueOrDefault(e.Id,"未核對"):null};
                groups[AtlasGroup(key.Kind)].Add(item);
                if (atlas.Points.ContainsKey(key)) groups[AtlasChart].Add(item);
            }
            issues[TreasureOrigins]=null;
            if (worldSpoilers==2)
            {
                IReadOnlyDictionary<int,SeaFloatingProgress>? floating=null;
                try { floating=file.ReadSeaFloatingProgress(); }
                catch (Exception ex) when (ex is InvalidDataException or OverflowException)
                { issues[TreasureOrigins]="本槽漂浮補給紀錄拒讀，仍可查生成設定。"; }
                var origins=atlas.TreasureSources.Select(source=>source.Kind!="海上漂浮物"?source:source with
                {
                    Detail=source.Detail+"\n"+(floating==null?"本槽漂浮補給紀錄拒讀，拾取狀態未核對。":
                        floating.GetValueOrDefault(source.Id).Describe())
                }).Concat(catalog.ReadLandTreasureEvents(atlas));
                try { origins=origins.Concat(file.ReadSeaLoot(catalog.Progress)); }
                catch (Exception ex) when (ex is InvalidDataException or OverflowException)
                { issues[TreasureOrigins]+="本槽漂流戰利品拒讀。其他來源仍可查閱。"; }
                if (!atlas.Loaded || atlas.Issues.Any(s=>s.Contains("拒讀")))
                    issues[TreasureOrigins]+="部分設定未核對，僅列可讀來源。";
                foreach (var origin in origins.OrderBy(o=>o.Kind).ThenBy(o=>o.Id))
                    groups[TreasureOrigins].Add(new(new(origin.Kind,origin.Id),$"{origin.Kind} · {origin.Title}",
                        origin.Detail+" "+origin.Rule,()=>TreasureOriginCard(origin,FollowAtlas))
                        {Subtype=origin.Kind,Acquired="未核對",Rule=Rule(origin)});
            }
            else issues[TreasureOrigins]="切換至「完整流程」可查海上與陸地生成條件及本槽漂流位置。";
            foreach (var entry in catalog.Journal)
            {
                if (entry.TaskData!=null)
                {
                    int group=entry.Category=="進行中任務" ? ActiveTasks : DoneTasks;
                    var task=catalog.ResolveTask(entry.Id);
                    groups[group].Add(new(new(entry.Category,entry.Id),entry.Name,
                        $"{entry.Category} {entry.State} {task?.Category??"未分類"} {task?.RoleLabel}",
                        ()=>WorldTaskCard(entry,worldSpoilers,task)));
                }
                if (entry.Category=="藏寶線索")
                    groups[Treasures].Add(new(new(entry.Category,entry.Id),entry.Name,entry.State,()=>
                    {
                        var body=Stack(Split(LabelText($"{entry.Name}　#{entry.Id}",17,Dark,true),Badge(entry.State)),
                            Line(Note("實機座標未核對。線索、挖掘與領取各自記錄。",Dark)),
                            Note("來源　藏寶線索 · 根欄 31。此處只列本槽紀錄。"),
                            Note(worldSpoilers==2 ? entry.Detail : "完整流程可展開已收錄的線索說明。"));
                        var key=new AtlasKey(AtlasKind.Treasure,entry.Id);
                        if (atlas.Entries.ContainsKey(key)) body.Children.Add(ActionButton("查看寶物與來源",()=>FollowAtlas(key,false)));
                        return Card(body);
                    }){Acquired=catalog.Acquisition(new(AtlasKind.Treasure,entry.Id)),Subtype="藏寶線索"});
            }
            foreach (var v in catalog.GuideVariables(worldSpoilers))
            {
                string visible=v.Event is { } e ? EventFlags(e,worldSpoilers) : "";
                var entry=new WorldItem(new(v.Code,v.Id,v.Field,v.Kind),$"{v.Code}　{v.Name} · {v.Owner}",
                    $"{v.Source} {v.Visible(worldSpoilers)} {visible}",()=>WorldVariableCard(v,worldSpoilers,catalog));
                if (worldSpoilers==2 && StoryStart(catalog,entry,Variables) is { } subject)
                    entry=entry with {Keywords=entry.Keywords+" "+string.Join(" ",catalog.UsesOf(subject)
                        .Select(u=>u.Key).Where(k=>k.Length>0).Distinct())};
                groups[Variables].Add(entry);
            }
            issues[Research]=worldSpoilers<2?"切換至「完整流程」可依來源、原鍵及編號查證。":
                catalog.Scanned.Values.Any(v=>v==null)?"部分來源拒讀，未讀範圍　"+
                    string.Join("、",catalog.Scanned.Where(p=>p.Value==null).Select(p=>p.Key)):null;
            foreach (var (issue,i) in catalog.Issues.Select((value,index)=>(value,index)))
                groups[Review].Add(new(new(issue.Source,issue.Id,i),issue.Source,issue.Reason,()=>Card(Stack(
                    Split(LabelText(issue.Source+(issue.Id!=0 ? $"　#{issue.Id}" : ""),16,Dark,true),Badge("待查證")),
                    Line(Note(issue.Reason,"#A05625")),
                    Note(issue.Event is { } row ? EventFlags(row,0) : "請核對同版資料與本槽紀錄。"),
                    Note("僅供查閱。未核對前不據此推定事件或提供修改。")))));
            if (worldSpoilers==2)
            {
                int index=0;
                foreach (string issue in atlas.Issues)
                    groups[Review].Add(new(new("Atlas",0,index++),"大地圖查漏　·　"+issue,issue,
                        ()=>Card(Stack(LabelText("大地圖查漏",16,Dark,true),Note(issue,"#A05625")))));
            }
            foreach (var state in states)
            {
                var p=state.Person;
                string reward="";
                if (worldSpoilers==2 && DiscoveryCatalog.Current.Profile(p.Id) is { Reward: >0 } profile)
                    reward=Items.FirstOrDefault(i=>i.Id==profile.Reward && i.Category is "一般物品" or "藏寶圖")?.Name ?? $"#{profile.Reward}";
                if (worldSpoilers==2 && p.Id==303)
                    groups[TrialPage].Add(new(new("酒館人物",p.Id),$"好感度　·　{SocialName(p.Id)}",
                        $"V01 酒館 {WorldPorts.Name(p.Port)}",()=>WorldContact(file,state,disk,
                            staged ? saved?.GetValueOrDefault(p.Id) : state,reward)));
                groups[WorldPeople].Add(new(new("酒館人物",p.Id),$"{SocialName(p.Id)}　·　{WorldPorts.Name(p.Port)}",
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
                groups[Months].Add(new(new(h.Category,h.Id,h.First,h.Last),label,when,()=>Card(Stack(LabelText($"{label}  #{h.Id}",16,Dark,true),
                    Line(LabelText(when,16,Teal,true)), Note("來源　本槽日誌與月份條件。其他前置仍待確認，請親自探索。")))));
            }
            PopulatePeople(groups,catalog,file,date,FollowPerson,FollowTask);
            branches.Clear();
            PopulateTasks(groups,branches,catalog,file.Hero,worldSpoilers);
            taskMenu.Reset();
            issues[StoryEvents]=worldSpoilers<2?"選擇「完整流程」查看事件定義、各組條件與後續動作。":
                DiscoveryCatalog.Current.Stories.EventError;
        }

        int? trackedId=catalog.Journal.FirstOrDefault(e=>e.TaskData?.Tracking>0)?.TaskData?.Tracking;
        if (trackedId is int trackedTaskId && catalog.ResolveTask(trackedTaskId)==null) trackedId=null;
        bool MissingLinks()=>worldGroup==TaskQuery && taskMenu.Branch && catalog.Scanned["分支與目標"]==null;
        void Show()
        {
            if (filtering) return;
            detail.Children.Clear();
            if (worldGroup==Voyage || worldGroup==TaskQuery && pathView!=null) return;
            if (issues[worldGroup] is string warning) detail.Children.Add(Note(warning,"#A05625"));
            if (MissingLinks()) detail.Children.Add(Note("分支關聯未核對，僅列已讀到的目標。","#A05625"));
            var item=results.SelectedItem as WorldItem;
            if (worldGroup==Companions) MissingHistory(detail,membership,roster);
            if (worldGroup==TaskQuery) taskMenu.ExplainHistory(detail);
            if (QuestPage(worldGroup)) QuestPlaceholder(placeholder,results,trackedId);
            else {placeholder.Text="";placeholder.Visibility=Visibility.Collapsed;}
            if (worldGroup is Guide or Variables)
            {
                bool variables=worldGroup==Variables;
                detail.Children.Add(ActionButton(variables?"目前任務的變數":"依任務查詢",()=>
                {
                    trail.Clear();
                    if (worldSelections.GetValueOrDefault(TaskQuery).Key is { } key &&
                        walks.TryGetValue((TaskQuery,key),out var current))
                    {
                        current.Variables=variables;
                        current.Guide=!variables;
                    }
                    SelectGroup(TaskQuery);
                },true));
            }
            if (trail.Count>0 && worldGroup is TrialPage or StoryEvents or Persons) detail.Children.Add(ActionButton("返回原查詢",Back,true));
            if (trail.Count>0 && (atlasPage(worldGroup) || worldGroup==Places)) detail.Children.Add(ActionButton("返回來源",Back,true));
            worldSelections[worldGroup]=(search.Text,item?.Key ?? worldSelections.GetValueOrDefault(worldGroup).Key);
            if ((issues[worldGroup]!=null || MissingLinks()) && results.Items.Count==0) return;
            if (QuestPage(worldGroup))
            {
                StoryNode Root(WorldItem i)=>i.Task?.Definition is { } t?StoryNode.Task(t):
                    catalog.ResolveTask(i.Key.Id) is { } known && i.Task==null?StoryNode.Task(known):new("未分類",i.Key.Id);
                void CloseQuest()
                {
                    openedQuests.Remove(worldGroup);
                    worldSelections[worldGroup]=(search.Text,null);
                    filtering=true;
                    results.SelectedItem=null;
                    filtering=false;
                    Show();
                }
                void OpenQuest(WorldItem i)
                {
                    openedQuests[worldGroup]=i.Key;
                    filtering=true;
                    results.SelectedItem=i;
                    filtering=false;
                    Show();
                    ScrollToQuest(detail);
                }
                if (item==null)
                {
                    detail.Children.Add(QuestList(catalog,results.Items.Cast<WorldItem>(),Root,worldSpoilers,trackedId,OpenQuest));
                    return;
                }
                FrameworkElement Workspace(FrameworkElement view,Action<WorldItem> choose)=>
                    QuestWorkspace(catalog,view,results,Root,worldGroup==TaskQuery?taskMenu:null,trackedId,choose);
                if (item.Key!=openedQuests.GetValueOrDefault(worldGroup))
                {
                    detail.Children.Add(Workspace(QuestIntro(catalog,Root(item),item,worldSpoilers,()=>OpenQuest(item),CloseQuest),
                        i=>results.SelectedItem=i));
                    return;
                }
                var focus=walks.GetValueOrDefault((worldGroup,item.Key))?.Current??item.Task?.Route?.LastOrDefault()?.To;
                detail.Children.Add(Workspace(QuestSop(catalog,Root(item),item,worldSpoilers,CloseQuest,questView,focus),
                    i=>results.SelectedItem=i));
                if (worldSpoilers<2)
                {
                    detail.Children.Add(item.Show());
                    return;
                }
            }
            if (item!=null && worldSpoilers==2 && (item.Advice?.Node??StoryStart(catalog,item,worldGroup)) is { } start && start.Id>0)
            {
                var handle=(worldGroup,item.Key);
                if (worldGroup==Variables)
                {
                    var buttons=Stack();
                    foreach (var use in catalog.UsesOf(start).DistinctBy(u=>(u.Task,u.Goal)))
                    {
                        var target=catalog.Definition(use.Task);
                        if (target==null) continue;
                        var action=ActionButton($"{target.Name}　·　{ObjectiveText(catalog,use.Goal)}　#{use.Goal.Id}",()=>
                        {
                            double offset=Viewport.VerticalOffset;
                            void Return()
                            {
                                Show();
                                Viewport.UpdateLayout();
                                Viewport.ScrollToVerticalOffset(offset);
                            }
                            detail.Children.Clear();
                            detail.Children.Add(QuestSop(catalog,use.Task,null,worldSpoilers,Return,new(),use.Goal,"返回變數"));
                            detail.BringIntoView();
                        },true);
                        AutomationProperties.SetName(action,$"查看目標 {use.Task.Id}/{use.Goal.Id}");
                        buttons.Children.Add(action);
                    }
                    if (buttons.Children.Count>0)
                        detail.Children.Add(new Expander {Header=$"關聯目標　{buttons.Children.Count} 步",
                            Content=buttons,IsExpanded=buttons.Children.Count<=4});
                }
                if (!walks.TryGetValue(handle,out var walk) && worldGroup is TaskQuery or StoryEvents or Guide)
                {
                    walks.Add(handle,walk=new(start){Guide=worldGroup==Guide});
                    if (item.Task?.Route is { } route)
                        foreach (var edge in route) walk.Move(new(edge));
                }
                if (walk!=null)
                {
                    detail.Children.Add(Flow(catalog,walk,Show,FollowAtlas));
                    if (worldGroup is not (TaskQuery or StoryEvents or Guide))
                        detail.Children.Add(ActionButton("返回查詢",()=>{ walks.Remove(handle); Show(); },true));
                }
                else if (catalog.Graph.Moves(start).Any())
                    detail.Children.Add(ActionButton("依任務查詢",()=>{walks[handle]=new(start);Show();}));
                var current=walk?.Current??start;
                if (current.Kind=="物品") detail.Children.Add(StockTrialCard(file,disk,catalog,current.Id));
                else if (current.IsGoal)
                    foreach (var supply in catalog.Supplies(current).Where(s=>!s.Completed))
                        detail.Children.Add(StockTrialCard(file,disk,catalog,supply.Item));
                foreach (int id in TrialBooks(catalog,current))
                    detail.Children.Add(ActionButton($"試算閱讀門檻 #{id}",()=>
                    {
                        trail.Push((worldGroup,search.Text,item.Key,Viewport.VerticalOffset,null));
                        worldSelections[TrialPage]=($"#{id}",new("書籍",id));
                        SelectGroup(TrialPage);
                        detail.BringIntoView();
                    }));
            }
            detail.Children.Add(item?.Show() ?? Card(Note(results.Items.Count==0 ?
                "沒有符合的紀錄，請更換搜尋條件。" : "請選擇要查閱的對象。")));
        }
        void FilterWorld(bool restoreOnly=false)
        {
            if (filtering) return;
            filtering=true;
            string query=search.Text.Trim().Normalize(NormalizationForm.FormKC);
            bool tasks=worldGroup==TaskQuery;
            var rows=tasks && taskMenu.Branch?branches:groups[worldGroup];
            var found=rows.Where(p=>p.Matches(query) && (!tasks || taskMenu.Accept(p)) &&
                (worldGroup!=Companions || MatchCrew(catalog,p.Key.Id,membership,roster)) &&
                (!atlasPage(worldGroup) || ((acquired.SelectedIndex<=0 || p.Acquired==acquired.SelectedItem as string) &&
                    (atlasType.SelectedIndex<=0 || p.Subtype==atlasType.SelectedItem as string) &&
                    (spawnRule.SelectedIndex<=0 || p.Rule==spawnRule.SelectedItem as string))) &&
                p.Finding?.Matches(kindMenu.SelectedItem)!=false).ToArray();
            title.Text=(issues[worldGroup]!=null || MissingLinks()) && found.Length==0 ? $"{categories[worldGroup]}　·　未核對" :
                $"{categories[worldGroup]}　·　符合 {found.Length} 筆";
            if (tasks) title.Text+="　"+taskMenu.Summary;
            results.ItemsSource=found;
            var prior=worldSelections.GetValueOrDefault(worldGroup);
            bool autoSelect=!restoreOnly && found.Length==1 &&
                (atlasPage(worldGroup) || worldGroup is StoryEvents or Research or Persons or Companions or TrialPage);
            results.SelectedItem=autoSelect ? found[0] :
                prior.Key!=null ? found.FirstOrDefault(p=>p.Key==prior.Key) :
                !restoreOnly && found.Length==1 && !QuestPage(worldGroup) ? found[0] : null;
            filtering=false;
            Show();
        }
        static void Highlight(Button button,bool selected)
        {
            button.Background=Ink(selected ? Teal : "#EFF5F6");
            button.Foreground=Ink(selected ? "#FFFFFF" : Dark);
            button.FontWeight=selected ? FontWeights.Bold : FontWeights.Normal;
        }
        static Button Tab(Grid grid,string label,Action click,int columns=0)
        {
            int col=columns==0?grid.Children.Count:grid.Children.Count%columns;
            int row=columns==0?0:grid.Children.Count/columns;
            if (grid.ColumnDefinitions.Count<=col) grid.ColumnDefinitions.Add(new ColumnDefinition());
            if (grid.RowDefinitions.Count<=row) grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            var button=ActionButton(label,click);
            Grid.SetRow(button,row);
            button.Margin=new Thickness(col==0 ? 0 : 5,row==0?0:5,0,0);
            button.Padding=new Thickness(4,8,4,8);
            AutomationProperties.SetName(button,label);
            Grid.SetColumn(button,col);
            grid.Children.Add(button);
            return button;
        }
        void SelectGroup(int index,bool restoreOnly=false)
        {
            worldGroup=index;
            if (index==Research && worldSpoilers==2 && groups[Research].Count==0)
                foreach (var (row,i) in catalog.Candidates.Select((value,index)=>(value,index)))
                    groups[Research].Add(new(new("研究",row.Key.Id,i),$"{row.Group} · {row.Key.Kind} {row.Key.Token}",
                        row.Detail+" "+row.Sources,()=>FindingCard(row)){Finding=row});
            researchFilter.Visibility=index==Research && worldSpoilers==2?Visibility.Visible:Visibility.Collapsed;
            questions.Visibility=index==Guide?Visibility.Visible:Visibility.Collapsed;
            if (index==Guide) Answers();
            void DisplayPaths()
            {
                pathTools.Children.Clear();
                if (index==Voyage)
                {
                    lookup.Visibility=taskMenu.Panel.Visibility=Visibility.Collapsed;
                    pathTools.Visibility=Visibility.Visible;
                    worldSelections[Voyage]=("",null);
                    voyageView??=worldSpoilers==2 ? VoyageBrowser(catalog,file,FollowAtlas,FollowPerson) :
                        Card(Note("請切換至「完整流程」選取任務目標並規劃港序。"));
                    pathTools.Children.Add(voyageView);
                    return;
                }
                bool expanded=index==TaskQuery && pathView!=null;
                taskMenu.Panel.Visibility=index==TaskQuery && !expanded?Visibility.Visible:Visibility.Collapsed;
                lookup.Visibility=expanded?Visibility.Collapsed:Visibility.Visible;
                pathTools.Visibility=index==TaskQuery && worldSpoilers==2?Visibility.Visible:Visibility.Collapsed;
                if (pathTools.Visibility!=Visibility.Visible) return;
                pathTools.Children.Add(ActionButton(expanded?"返回任務與分支":"判讀分支與結局",()=>
                {
                    pathView=expanded?null:PathBrowser(catalog,FollowAtlas);
                    DisplayPaths();
                    Show();
                }));
                if (pathView!=null) pathTools.Children.Add(pathView);
            }
            if (index!=TaskQuery && trail.Count==0) pathView=null;
            DisplayPaths();
            int current=Array.FindIndex(pages,p=>p.Groups.Contains(index));
            worldSubpages[current]=index;
            for (int i=0;i<pageButtons.Count;i++) Highlight(pageButtons[i],i==current);
            filtering=true;
            compact.SelectedIndex=current;
            scope.Visibility=current==2?Visibility.Collapsed:Visibility.Visible;
            if (current!=2)
            {
                string[] options=pages[current].Groups.Select(id=>categories[id]).ToArray();
                if (scope.ItemsSource is not string[] previous || !previous.SequenceEqual(options))
                    scope.ItemsSource=options;
                scope.SelectedItem=categories[index];
            }
            var tracked=catalog.Variables.FirstOrDefault(v=>v.Code=="V03");
            overview.Text=index switch
            {
                ActiveTasks or DoneTasks => tracked==null ? "任務簿未核對" :
                    (tracked.Id>0 ? $"追蹤中　#{tracked.Id}" : "未指定追蹤")+
                    $"　·　進行中 {groups[ActiveTasks].Count}　·　已完成 {groups[DoneTasks].Count}",
                Variables=>"本槽中文變數目錄　·　搜尋 V01–V10、持有對象或用途",
                TaskQuery=>worldSpoilers==2?"同版任務與本槽委託　·　未列進度不代表未觸發":"只列本槽任務　·　完整流程可查其他任務、港口和目標",
                StoryEvents=>"事件依來源分列　·　條件與動作分開查閱",
                >=AtlasItems and <=AtlasChart=>AtlasSummary(atlas,index,worldSpoilers),
                TreasureOrigins=>"選擇海上或陸地來源，查看生成機會、事件與本槽實例。",
                Companions=>"主角與固定夥伴　·　選擇角色查看同行、屬性、技能及語言",
                Persons=>"人物依角色編號分列　·　完整流程另列其他劇情人物與設定",
                Schedule=>"日期及任務期限　·　完整流程另列事件表月份窗口",
                Treasures=>"本槽藏寶線索　·　可按名稱或編號查詢",
                Voyage=>"比較航程　·　依本次快照唯讀規劃，換槽或重掃時清除",
                Guide=>"選擇一個問題，再選下方結果查閱依據與下一步",
                TrialPage=>"選閱讀門檻或酒館好感度，核對單項差異、影響與開放條件",
                Research=>"依原鍵、中文或 #來源編號回查　·　不推定觸發狀態",
                Review=>"查漏範圍限本次已接入的來源　·　下方可比較兩份進度",
                _=>"本槽人物與月份提示　·　地點依同版設定列出"
            };
            coverage.Visibility=index==Review ? Visibility.Visible : Visibility.Collapsed;
            compare.Visibility=current==4 ? Visibility.Visible : Visibility.Collapsed;
            coverage.Text="查漏範圍（本槽讀取筆數）　"+string.Join("　·　",catalog.Scanned
                .Where(s=>worldSpoilers==2 || s.Key is not ("分支與目標" or "任務關聯索引" or "目標設定" or "條件設定"))
                .Select(s=>$"{s.Key} {s.Value?.ToString() ?? "拒讀"}"));
            atlasFilters.Visibility=current==2?Visibility.Visible:Visibility.Collapsed;
            crewFilters.Visibility=index==Companions?Visibility.Visible:Visibility.Collapsed;
            atlasKind.SelectedIndex=Array.IndexOf(atlasGroups,index);
            typeField.Visibility=acquiredField.Visibility=basis.Visibility=
                atlasPage(index)?Visibility.Visible:Visibility.Collapsed;
            ruleField.Visibility=Visibility.Collapsed;
            if (atlasPage(index))
            {
                var prior=atlasSettings.GetValueOrDefault(index);
                var types=groups[index].Select(i=>i.Subtype).OfType<string>().Distinct().Order().Prepend("全部").ToArray();
                atlasType.ItemsSource=types;
                atlasType.IsEnabled=types.Length>1;
                atlasType.SelectedIndex=Math.Max(0,Array.IndexOf(types,prior.Type));
                var rules=groups[index].Select(i=>i.Rule).OfType<string>().Distinct().Order().Prepend("全部").ToArray();
                ruleField.Visibility=rules.Length>1 && index is AtlasTreasures or TreasureOrigins?
                    Visibility.Visible:Visibility.Collapsed;
                spawnRule.ItemsSource=rules;
                spawnRule.SelectedIndex=ruleField.Visibility==Visibility.Visible?Math.Max(0,Array.IndexOf(rules,prior.Rule)):0;
                acquired.SelectedIndex=prior.State;
                basis.Text=index switch
                {
                    TreasureOrigins=>"生成設定不代表本次已出現。取得狀態須有當次拾取紀錄，缺少紀錄時列為未核對。",
                    AtlasTreasures or Treasures=>"取得依據　已挖掘。僅有線索或發現紀錄，仍需挖掘。領獎另行核對。",
                    AtlasWrecks=>"取得依據　已打撈。僅有沉船位置或線索，仍需打撈。",
                    AtlasDiscoveries=>"取得依據　已有發現紀錄。報告及領獎另行核對。",
                    AtlasClues=>"取得依據　現有或已完成的線索。",
                    AtlasChart=>"依目標種類核對挖掘、打撈或發現紀錄。",
                    _=>"取得依據　目前持有或曾經取得。已用完也保留取得紀錄。"
                };
            }
            search.Text=worldSelections.GetValueOrDefault(index).Query ?? "";
            filtering=false;
            FilterWorld(restoreOnly);
        }
        void SelectWorkspace(int workspace)
        {
            trail.Clear();
            SelectGroup(worldSubpages.GetValueOrDefault(workspace,pages[workspace].Groups[0]));
        }
        foreach (var (page,i) in pages.Select((p,i)=>(p,i)))
            pageButtons.Add(Tab(tabs,page.Title,()=>SelectWorkspace(i)));
        compact.SelectionChanged+=(_,_)=>
        {
            if (!filtering && compact.SelectedIndex>=0) SelectWorkspace(compact.SelectedIndex);
        };
        scope.SelectionChanged+=(_,_)=>
        {
            if (filtering || scope.SelectedItem is not string name) return;
            trail.Clear();
            SelectGroup(Array.IndexOf(categories,name));
        };
        results.SelectionChanged+=(_,_)=>
        {
            if (filtering) return;
            if (QuestPage(worldGroup)) openedQuests.Remove(worldGroup);
            Show();
            if (QuestPage(worldGroup) && results.SelectedItem!=null) ScrollToQuest(detail);
        };
        void RefreshAdvice()
        {
            trail.Clear();
            worldSelections.Remove(Guide);
            foreach (var key in walks.Keys.Where(k=>k.Item1==Guide).ToArray()) walks.Remove(key);
            SelectGroup(Guide);
        }
        question.SelectionChanged+=(_,_)=>RefreshAdvice();
        period.SelectionChanged+=(_,_)=>RefreshAdvice();
        kindMenu.SelectionChanged+=(_,_)=>
        {
            if (worldGroup!=Research || worldSpoilers<2) return;
            trail.Clear();
            FilterWorld();
        };
        taskMenu.Changed+=()=>FilterWorld();
        atlasKind.SelectionChanged+=(_,_)=>
        {
            if (filtering || atlasKind.SelectedIndex<0) return;
            trail.Clear();
            SelectGroup(atlasGroups[atlasKind.SelectedIndex]);
        };
        foreach (var selector in new[]{acquired,atlasType,spawnRule})
            selector.SelectionChanged+=(_,_)=>
            {
                if (filtering || !atlasPage(worldGroup)) return;
                atlasSettings[worldGroup]=(atlasType.SelectedItem as string,acquired.SelectedIndex,spawnRule.SelectedItem as string);
                FilterWorld();
            };
        taskMenu.Cleared+=()=>{openedQuests.Remove(TaskQuery);worldSelections.Remove(TaskQuery);search.Clear();FilterWorld();};
        search.TextChanged+=(_,_)=>{ if (!filtering) trail.Clear(); FilterWorld(); };
        foreach (var selector in new[]{membership,roster})
            selector.SelectionChanged+=(_,_)=>{ if (worldGroup==Companions) FilterWorld(); };
        mode.SelectionChanged+=(_,_)=>
        {
            bool lowering=mode.SelectedIndex<worldSpoilers;
            pathView=voyageView=null;
            worldSpoilers=mode.SelectedIndex;
            walks.Clear();
            trail.Clear();
            Populate();
            if (lowering)
            {
                openedQuests.Remove(TaskQuery);
                foreach (var (id,key) in openedQuests.ToArray())
                    if (!groups[id].Any(item=>item.Key==key)) openedQuests.Remove(id);
                atlasSettings.Clear();
                foreach (int id in new[]{TaskQuery,StoryEvents,Guide,TrialPage,Research})
                    worldSelections.Remove(id);
                foreach (var (id,selection) in worldSelections.ToArray())
                {
                    string query=(selection.Query??"").Trim().Normalize(NormalizationForm.FormKC);
                    if (query.Length>0 && !groups[id].Any(item=>item.Matches(query)))
                        worldSelections.Remove(id);
                    else if (selection.Key!=null && !groups[id].Any(item=>item.Key==selection.Key && item.Matches(query)))
                        worldSelections[id]=(query,null);
                }
                kindMenu.SelectedIndex=0;
            }
            SelectGroup(worldGroup,restoreOnly:lowering);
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
            "列出人物、線索、日期、港口、物品與探索紀錄。其他變更請核對草稿總表。"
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
        var actions=new StackPanel();
        input.TextChanged += (_,_) => {message.Text="";actions.Children.Clear();};
        void Preview()
        {
            try
            {
                actions.Children.Clear();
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
                    (worldGroup==TrialPage ? "預覽不會寫回。線索、贈禮與獎勵不變。跨過門檻可能略過互動。" :
                     "此頁僅供試算，不會加入草稿或寫回。線索、贈禮與獎勵不變。跨過門檻可能略過互動，本局遊戲內效果尚未驗證。");
                if (worldSpoilers>=1 && value!=person.Favor)
                {
                    var known=DiscoveryCatalog.Current.TavernThresholds;
                    var crossed=known.Where(t=>(person.Favor>=t)!=(after.Favor>=t)).ToArray();
                    summary+="\n跨過好感門檻　"+(known.Count==0?"未核對":crossed.Length==0?"無":
                        string.Join("、",crossed.Select(t=>t+(value>person.Favor?"（達到）":"（降至門檻下）"))))+
                        "。請親自交談，階段與可接任務不隨試算推進。取消可撤下試算。";
                }
                if (worldGroup==TrialPage && value!=person.Favor)
                {
                    var scope=WorldGate.Favor(Game.Build(),file.Hero,state,value);
                    summary+="\n"+WorldGate.Explain(scope,$"好感度 #{person.Id}","遊戲內交談",DraftApplies(disk))+
                        "\n既有入口　酒館與船員 → 酒館侍女 → 編輯好感度。";
                    OfferSingle(actions,file,disk,scope,bytes);
                }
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
        body.Children.Add(actions);
        return Card(body);
    }
}
