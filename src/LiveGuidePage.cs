using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SailingEra;

public partial class BridgeWindow
{
    private Action? stopGuide;
    private readonly SemaphoreSlim originalRead=new(1,1);
    private async Task<StoryFrame?> ReadOriginalStory(RunningGame game,StoryQuery query,CancellationToken token)
    {
        await originalRead.WaitAsync(token);
        try { return await Task.Run(()=>game.ReadStory(query,token),token); }
        finally { originalRead.Release(); }
    }
    internal Func<StoryQuery,CancellationToken,Task<StoryFrame?>>? ReadGuideFrame {get;set;}
    private void StopGuide()
    {
        var end=stopGuide;
        stopGuide=null;
        end?.Invoke();
    }

    private sealed record SourceChoice(AtlasEntry Entry)
    {
        public override string ToString()=>Entry.Title;
    }

    private static string LiveCoverage(StoryFrame f,StoryQuery q)
    {
        static string Rows(string name,int? n)=>n.HasValue?$"{name} {n}":name+"未核對";
        static string Read(string name,int? n,int requested)=>requested==0?name+"未查":
            n==null?name+"未核對":$"{name} {n}/{requested}"+(n<requested?" 部分缺讀":"");
        return "當局唯讀　"+string.Join("　·　",Rows("進行中",f.Doing?.Length),Rows("完成",f.Done?.Length)+(f.Done is {Length:>0}?"（完成任務僅讀編號）":""),
            f.Doing==null || f.Doing.Any(t=>t.Objectives==null || t.Extra==null)?"進行中目標未全讀":f.Doing.Length==0?"無進行中目標":"進行中目標已讀",
            f.Date?.ToString("yyyy-MM-dd")??"日期未核對",Read("背包",f.Items.Length,q.Items.Length),
            Read("船艙",f.Cargo?.Length,q.Items.Length),Read("人物",f.Roles.Length,q.Roles.Length),
            Read("線索",f.Clues.Length,q.Clues.Length),Rows("寶物名單",f.Treasures?.Length),Rows("沉船名單",f.Wrecks?.Length));
    }

    private void OpenLiveGuide()
    {
        if (Game.Build()!=Game.Supported || stopGuide!=null) return;
        var chrome=new FrameworkElement[]{SaveLabel,SlotChoice,ReloadButton,FolderButton,SaveFooter,LiveStatus,LiveDot};
        var visibility=chrome.Select(element=>element.Visibility).ToArray();
        string caption=LiveHeading.Text;
        foreach (var element in chrome) element.Visibility=Visibility.Collapsed;
        LiveHeading.Text="遊戲當局　／　唯讀攻略";
        LiveHeading.Visibility=Visibility.Visible;
        var saved=PageBody.Children.Cast<UIElement>().ToArray();
        var offset=Viewport.VerticalOffset;
        PageBody.Children.Clear();
        Viewport.ScrollToTop();
        var model=new StoryFollow();
        var source=Menu("當局讀取方式",new[]{"原版當局","攻略模組"});
        source.SelectedIndex=0;
        var state=Note("尚未啟用。原版可直接讀取港內及海上進度。",Teal);
        var identity=Note("只讀遊戲當局，不沿用已存進度或草稿。");
        var mode=Menu("劇透層級",new[]{"提示","詳細條件","完整流程"});
        mode.SelectedIndex=worldSpoilers;
        var items=new List<WorldItem>();
        var menu=new TaskMenu(items);
        var rows=Menu("當局任務",Array.Empty<WorldItem>());
        var search=new TextBox {Height=40,Padding=new Thickness(8),VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(search,"搜尋當局任務");
        var result=Note("等待讀取");
        var placeholder=Note("",Teal);
        var detail=new StackPanel();
        var layer=QuestLayer.All;
        var questView=new QuestView();
        var resource=new StackPanel();
        var controls=new UniformGrid {Rows=1};
        bool updating=false;
        CancellationTokenSource? lifetime=null;
        StoryFeed? feed=null;
        AtlasKey? openResource=null;
        var visibleSources=new HashSet<AtlasKey>();
        Button start=null!,track=null!,pin=null!,outside=null!;
        var routes=new Dictionary<StoryNode,StoryEdge[][]>();
        var knownTasks=new Dictionary<int,StoryTask>();
        var stories=DiscoveryCatalog.Current.Stories;
        var db=DiscoveryCatalog.Current.Atlas;
        var coverage=Note("啟動後會列出已核對的當局資料。切換讀取方式前請暫停。");
        source.SelectionChanged+=(_,_)=>state.Text=source.SelectedIndex==0
            ?"原版可直接讀取港內及海上進度。":"需要同版遊戲端攻略模組。";
        var kind=Menu("當局來源類別",new[]{"背包與船艙","寶物","沉船"});
        kind.SelectedIndex=0;
        var lookup=new TextBox {Padding=new Thickness(6),VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(lookup,"搜尋當局來源");
        var matches=Menu("當局來源對象",Array.Empty<SourceChoice>());
        var sourceState=Note("",Teal);
        var picker=Stack(Split(kind,Split(lookup,matches,40),26),sourceState);
        picker.Visibility=Visibility.Collapsed;
        start=ActionButton("跟隨遊戲進度",()=>{if (lifetime!=null) Pause(); else Begin();});
        track=ActionButton("跟隨遊戲追蹤",()=>
        {
            model.Track();
            questView=new();
            layer=model.Walk==null?QuestLayer.All:QuestLayer.Steps;
            Filter();
            if (model.Walk!=null) ScrollToQuest(detail);
        });
        pin=ActionButton("固定查看",()=>{model.Pin(model.Walk);Filter();});
        foreach (var b in new[]{start,track,pin}) {b.Margin=new Thickness(0,4,5,4);controls.Children.Add(b);}
        outside=ActionButton("查看已觸發",menu.ShowTriggered,true);
        outside.Visibility=Visibility.Collapsed;
        bool fromDraft=!worldSaved && SlotChoice.SelectedItem is Choice choice && DraftApplies(choice.Row);
        Heading("遊戲當局　·　唯讀攻略",ActionButton(fromDraft?"返回草稿進度":"返回已存進度",()=>
        {
            StopGuide();
            PageBody.Children.Clear();
            foreach (var child in saved) PageBody.Children.Add(child);
            Viewport.ScrollToVerticalOffset(offset);
        }));
        Add(Card(Stack(Split(Stack(state,identity),Split(source,mode),54),controls,coverage)));
        Add(picker,6);
        void RefreshSource()
        {
            sourceState.Text="";
            if (Level()!=2 || model.Catalog is not { } c) return;
            if (matches.SelectedItem is not SourceChoice {Entry:var entry})
            {
                sourceState.Text=lookup.Text.Trim()==""?"輸入名稱或 #編號，可另外追蹤一項來源。":"找不到對應的同版設定。";
                return;
            }
            string coords=db.Points.TryGetValue(entry.Key,out var point)?$"　·　航行座標 {SailingCoordinates.Format(point.X,point.Z)}　·　同版設定座標 X {point.X:R}　Z {point.Z:R}":"";
            sourceState.Text=$"{entry.Title}　{c.ResourceState(entry.Key)}{coords}";
        }
        void FindSource()
        {
            string q=lookup.Text.Trim();
            var filter=kind.SelectedIndex switch {1=>AtlasKind.Treasure,2=>AtlasKind.Wreck,_=>AtlasKind.Item};
            matches.ItemsSource=q==""?Array.Empty<SourceChoice>():db.Entries.Values.Where(e=>e.Key.Kind==filter &&
                (q.StartsWith('#')?q==$"#{e.Id}":e.Title.Contains(q,StringComparison.OrdinalIgnoreCase))).OrderBy(e=>e.Id).Select(e=>new SourceChoice(e)).ToArray();
            matches.SelectedIndex=matches.Items.Count>0?0:-1;
            RefreshSource();
        }
        void ResetPicker()
        {
            lookup.Clear();
            kind.SelectedIndex=0;
            picker.Visibility=Level()==2 && model.Catalog!=null?Visibility.Visible:Visibility.Collapsed;
            RefreshSource();
        }
        kind.SelectionChanged+=(_,_)=>FindSource();
        matches.SelectionChanged+=(_,_)=>RefreshSource();
        lookup.TextChanged+=(_,_)=>FindSource();
        Add(menu.Panel,6);
        Add(Split(Stack(Note("搜尋當局任務或 #編號"),search),Stack(result,QuestSelector(rows,placeholder)),38));
        Add(outside);
        Add(detail);Add(resource);
        int Level()=>mode.SelectedIndex;
        StoryNode Root(WorldItem item)=>new(item.Key.Kind,item.Task!.Route==null?item.Key.Id:item.Key.First);
        void Populate()
        {
            items.Clear();
            if (model.Catalog is not { } c) {menu.Reset();return;}
            var keys=c.Proofs.Keys.Where(k=>k.IsTask).ToList();
            // 只沿用這一局曾由目標配對成功的名稱。完成名單沒有個別步驟。
            foreach (var key in keys)
                if (c.Definition(key) is { } confirmed) knownTasks[key.Id]=confirmed;
            if (Level()==2)
            {
                var known=keys.Select(k=>k.Id).ToHashSet();
                keys.AddRange(stories.Tasks.Values.Where(t=>!known.Contains(t.Id)).Select(StoryNode.Task));
            }
            foreach (var root in keys)
            {
                var task=c.Definition(root);
                var ports=QuestPorts(c,task,Level());
                var status=c.Status(root);
                var known=root.Kind=="當局完成"?knownTasks.GetValueOrDefault(root.Id):task;
                var title=known is {Name.Length:>0}?known.Name:c.Caption(root);
                string keywords=$"{known?.RoleLabel} {QuestLandmarks(c,task,Level())}";
                items.Add(new(new(root.Kind,root.Id),title+" · "+status.Progress,keywords,()=>Note(status.Summary))
                {
                    Task=new(known,ports,false,status)
                    {
                        Source=c,
                        VisibleGoalIds=Level()<2?c.CurrentGoals(root).Select(node=>node.Id).ToHashSet():null
                    }
                });
                if (task==null) continue;
                if (!routes.TryGetValue(root,out var paths)) routes[root]=paths=c.Graph.Branches(root).ToArray();
                int i=0;
                foreach (var path in paths)
                {
                    i++;
                    var n=path[^1].To;
                    var s=c.Status(n);
                    if (Level()<2 && (s.Trigger!="已觸發" || !n.IsGoal)) continue;
                    var caption=Level()==2?c.Caption(n):n.ToString();
                    if (Level()<2) s=s with {Requirement="未核對"};
                    items.Add(new(new(root.Kind,n.Id,root.Id,i),title+" › "+caption+" · "+s.Trigger,"",()=>Note(s.Summary))
                        {Task=new(task,QuestBranchPorts(c,path),false,s,path){Source=c}});
                }
            }
            menu.RefreshOptions();
        }
        void Atlas(AtlasKey key,bool chart)
        {
            resource.Children.Clear();
            if (model.Catalog is not { } c || Level()!=2 || !db.Entries.TryGetValue(key,out var e)) return;
            openResource=key;
            var panel=Stack(LabelText(e.Title,16,Dark,true),Note(c.ResourceState(key)));
            foreach (var s in Routes(db,e)) panel.Children.Add(Note(SourceText(s,c,true)));
            if (db.Points.TryGetValue(e.Target??key,out var p))
            {
                panel.Children.Add(Note($"航行座標 {SailingCoordinates.Format(p.X,p.Z)}　·　同版設定　·　世界座標 X {p.X:R}　Z {p.Z:R}"));
                panel.Children.Add(AtlasPlot(db,p));
            }
            else panel.Children.Add(Note("固定座標未核對。"+e.Detail));
            panel.Children.Add(ActionButton("返回步驟",()=>{openResource=null;resource.Children.Clear();detail.BringIntoView();}));
            resource.Children.Add(Card(panel));
            if (!chart) resource.BringIntoView();
        }
        void Browse()
        {
            layer=QuestLayer.All;
            Filter();
            ScrollToQuest(detail);
        }
        void SelectQuest(WorldItem item,QuestLayer target)
        {
            questView.Child=null;
            var selected=new StoryWalk(Root(item));
            foreach (var edge in item.Task!.Route??[]) selected.Move(new(edge));
            model.Pin(selected);
            layer=target;
            Filter();
            ScrollToQuest(detail);
        }
        void Show()
        {
            openResource=null;
            visibleSources.Clear();
            detail.Children.Clear();resource.Children.Clear();
            var walk=model.Walk;
            QuestPlaceholder(placeholder,rows,model.Catalog?.Frame?.TracingTask);
            track.IsEnabled=model.Catalog!=null;
            pin.IsEnabled=walk!=null;
            if (model.Catalog is not { } c) return;
            if (layer==QuestLayer.All || walk==null)
            {
                if (walk!=null && c.Proofs.ContainsKey(walk.Root))
                    detail.Children.Add(Note((model.Following?"跟隨遊戲追蹤":"固定查看")+"　·　"+c.Caption(walk.Root),Teal));
                detail.Children.Add(QuestList(c,rows.Items.Cast<WorldItem>(),Root,Level(),c.Frame?.TracingTask,
                    item=>SelectQuest(item,QuestLayer.Steps)));
                return;
            }
            if (!c.Proofs.ContainsKey(walk.Root) && c.Proofs.Keys.Any(k=>k.IsTask && k.Id==walk.Root.Id))
            {
                questView=new();
                detail.Children.Add(Note("固定查看　·　同號任務的目標無法核對。暫停顯示步驟，等待新的進度。",Teal));
                detail.Children.Add(ActionButton("返回任務列表",Browse,true));
                return;
            }
            if (Level()<2 && !c.Proofs.ContainsKey(walk.Root))
            {
                detail.Children.Add(Note("固定查看　·　這項任務在目前的劇透層級中隱藏。",Teal));
                return;
            }
            var n=walk.Current;
            if (Level()<2 && walk.Path.Count!=0 &&
                (walk.Path.Count!=1 || !n.IsGoal || c.Status(n).Trigger!="已觸發")) n=walk.Root;
            var s=c.Status(n);
            detail.Children.Add(Note((model.Following?"跟隨遊戲追蹤":"固定查看")+"　·　"+c.Caption(walk.Root),Teal));
            var selected=rows.SelectedItem as WorldItem??items.FirstOrDefault(i=>i.Task?.Route==null && Root(i)==walk.Root);
            if (layer==QuestLayer.Summary)
            {
                detail.Children.Add(QuestWorkspace(c,QuestIntro(c,walk.Root,selected,Level(),()=>
                {
                    layer=QuestLayer.Steps;
                    Show();
                    ScrollToQuest(detail);
                },Browse),rows,Root,menu,c.Frame?.TracingTask,i=>SelectQuest(i,QuestLayer.Summary)));
                return;
            }
            detail.Children.Add(QuestWorkspace(c,QuestSop(c,walk.Root,selected,Level(),Browse,questView,n),
                rows,Root,menu,c.Frame?.TracingTask,i=>SelectQuest(i,QuestLayer.Summary)));
            if (Level()==2)
                detail.Children.Add(Flow(c,walk,()=>
                {
                    if (n!=walk.Current) model.Pin(walk);
                    Filter();
                },Atlas,visibleSources));
            else
            {
                if (n.IsGoal) detail.Children.Add(Note($"固定目標　{n}"));
                if (Level()==1) detail.Children.Add(Note(s.Summary));
            }
        }
        void Filter()
        {
            if (updating) return;
            updating=true;
            var walk=model.Walk;
            string q=search.Text.Trim();
            var found=items.Where(i=>menu.Branch==(i.Task!.Route!=null) && menu.Accept(i) && i.Matches(q)).ToArray();
            rows.ItemsSource=found;
            bool Same(WorldItem i)=>walk!=null && Root(i)==walk.Root && (i.Task!.Route==null ||
                walk.Path.Select(m=>m.Edge).SequenceEqual(i.Task.Route));
            rows.SelectedItem=layer==QuestLayer.All?null:found.FirstOrDefault(Same);
            bool hidden=layer!=QuestLayer.All && walk!=null && rows.SelectedItem==null;
            bool partial=model.Catalog?.Scanned.GetValueOrDefault("任務")==null ||
                model.Catalog.Frame?.Doing?.Any(t=>t.Objectives==null || t.Extra==null)==true;
            result.Text=(partial?"部分可讀　":"")+menu.Summary+"　"+(partial && found.Length==0?"未核對":$"{found.Length} 筆")+
                (hidden?"　選取在篩選外":"");
            outside.Visibility=hidden && model.Catalog?.Status(menu.Branch?walk!.Current:walk!.Root).Trigger=="已觸發"?
                Visibility.Visible:Visibility.Collapsed;
            updating=false;
            Show();
        }
        rows.SelectionChanged+=(_,_)=>
        {
            if (updating || rows.SelectedItem is not WorldItem item) return;
            SelectQuest(item,QuestLayer.Summary);
        };
        search.TextChanged+=(_,_)=>Filter();
        menu.Changed+=()=>{Populate();Filter();};
        menu.Cleared+=()=>{layer=QuestLayer.All;search.Clear();Populate();Filter();};
        mode.SelectionChanged+=(_,_)=>
        {
            updating=true;
            if (Level()<2) {questView.Child=null;search.Clear();}
            ResetPicker();
            Populate();menu.Reset();
            updating=false;Filter();
        };
        void Clear(string message)
        {
            knownTasks.Clear();
            model.Stop();
            layer=QuestLayer.All;
            items.Clear();
            routes.Clear();
            menu.Reset();
            state.Text=message;
            identity.Text="先前結果已失效，不沿用存檔。";
            coverage.Text="";
            search.Clear();
            ResetPicker();
            Filter();
        }
        void Cancel()
        {
            var active=lifetime;
            lifetime=null;
            source.IsEnabled=true;
            active?.Cancel();
            feed?.Dispose();
            feed=null;
        }
        void Pause()
        {
            Cancel();Clear("已暫停");start.Content="繼續同步";
        }
        stopGuide=()=>
        {
            Cancel();model.Stop();
            LiveHeading.Visibility=Visibility.Collapsed;
            LiveHeading.Text=caption;
            for (int i=0;i<chrome.Length;i++) chrome[i].Visibility=visibility[i];
        };
        QuestView? CurrentPreview()
        {
            if (layer!=QuestLayer.Steps || Level()!=2 || model.Walk is not { } walk || questView.Root!=walk.Root)
                return null;
            var current=questView;
            while (current.Child is { } child) current=child;
            return current;
        }
        StoryNode? PreviewStep(WorldCatalog c)
        {
            if (CurrentPreview() is not { } current) return null;
            var step=current.Selected;
            if (!step.IsGoal || c.Definition(current.Root) is not { } task ||
                !task.GoalIds.Contains(step.Id) || step!=StoryNode.Goal(task.Dynamic,step.Id)) return null;
            return step;
        }
        StoryQuery Query()
        {
            var facts=new HashSet<StoryNode>();
            if (model.Catalog is { } c)
            {
                // 只向同一局要求固定夥伴，名冊沒有回傳的角色維持未確認。
                foreach (var person in DiscoveryCatalog.Current.Locations.People.Values.Where(p=>p.Companion))
                    facts.Add(new("人物",person.Id));
                var steps=c.Proofs.Where(p=>p.Value.Active==true && p.Key.IsGoal).Select(p=>p.Key).ToList();
                if (model.Walk is { } w && Level()==2)
                {
                    steps.Add(w.Current);
                    void ReadRoute(StoryNode root)
                    {
                        facts.UnionWith(c.ResolutionClues(root,2));
                        foreach (int id in c.NextQuests(root,2).SelectMany(exit=>exit.ItemIds()))
                            facts.Add(new("物品",id));
                    }
                    ReadRoute(w.Root);
                    if (CurrentPreview() is { } page && page.Root!=w.Root) ReadRoute(page.Root);
                }
                if (PreviewStep(c) is { } preview) steps.Add(preview);
                foreach (var n in steps)
                {
                    foreach (var e in c.Graph.Facts(n).Where(e=>!e.Candidate)) facts.Add(e.To);
                    foreach (var key in c.QuestReadKeys(n)) facts.Add(key);
                }
            }
            int[] Ids(string kind)=>facts.Where(n=>n.Kind==kind && n.Id>0).Select(n=>n.Id).Distinct().Order().Take(4096).ToArray();
            int[] wanted=Ids("物品");
            if (Level()==2 && matches.SelectedItem is SourceChoice {Entry:{Key.Kind:AtlasKind.Item} item})
                wanted=wanted.Prepend(item.Id).Distinct().Take(4096).ToArray();
            return new(wanted,Ids("人物"),Ids("線索"));
        }
        void UpdateStock(HashSet<int> changes)
        {
            if (model.Catalog is not { } c) return;
            if (layer==QuestLayer.All && !menu.Branch)
            {
                Populate();
                Filter();
                return;
            }
            var affected=new HashSet<StoryNode>();
            foreach (int item in changes)
            {
                var key=new StoryNode("物品",item);
                foreach (var route in c.Graph.Dependents(key,includeSources:false))
                    foreach (var step in route) affected.Add(step.From);
            }
            bool refresh=false;
            if (menu.Branch)
                for (int i=0;i<items.Count;i++)
                {
                    var row=items[i];
                    if (row.Task?.Route is not { } route || !affected.Contains(route[^1].To)) continue;
                    var status=c.Status(route[^1].To);
                    if (Level()<2) status=status with {Requirement="未核對"};
                    items[i]=row with {Task=row.Task with {Status=status}};
                    refresh=true;
                }
            bool Changed(StoryNode goal)=>c.Graph.Facts(goal).Any(e=>e.To.Kind=="物品" && changes.Contains(e.To.Id)) ||
                c.QuestReadKeys(goal).Any(key=>key.Kind=="物品" && changes.Contains(key.Id));
            if (refresh) Filter();
            else if (model.Walk is { } w && (questView.Child!=null || affected.Contains(w.Current) || affected.Contains(w.Root) ||
                Changed(w.Current) || c.CurrentGoals(w.Root).Any(Changed) ||
                c.NextQuests(w.Root,Level()).Any(exit=>exit.ItemIds().Any(changes.Contains) ||
                    exit.Step is { } next && Changed(next)) ||
                PreviewStep(c) is { } preview && Changed(preview)))
                Show();
        }
        async void Begin()
        {
            using var mine=new CancellationTokenSource();
            lifetime=mine;
            source.IsEnabled=false;
            var original=source.SelectedIndex==0 && ReadGuideFrame==null?new RunningGame():null;
            using var reader=original==null?new StoryFeed():null;
            feed=reader;
            start.Content="暫停同步";
            state.Text="連線中";
            try
            {
                while (!mine.IsCancellationRequested)
                {
                    long generation=model.Generation;
                    var query=Query();
                    var frame=ReadGuideFrame!=null?await ReadGuideFrame(query,mine.Token):
                        original!=null?await ReadOriginalStory(original,query,mine.Token):
                        await reader!.ReadAsync(mine.Token,query);
                    if (lifetime!=mine || mine.IsCancellationRequested) return;
                    if (frame==null) Clear(original?.StoryStatus??"切場中");
                    else
                    {
                        bool baseline=model.Catalog?.Frame?.SessionId!=frame.SessionId;
                        if (baseline && model.Latest!=null)
                        {
                            // 新局先接任務，待清除舊選取後，才依新局條件查附加資料。
                            query=new([],[],[]);
                            frame=frame with {Items=[],Cargo=null,Roles=[],Clues=[]};
                        }
                        else if (!baseline)
                        {
                            var active=Query();
                            if (!query.Items.SequenceEqual(active.Items) || !query.Roles.SequenceEqual(active.Roles) ||
                                !query.Clues.SequenceEqual(active.Clues))
                            {
                                if (!model.Skip(frame,generation)) throw new InvalidDataException("已作廢的當局批次。");
                                continue;
                            }
                        }
                        var selection=model.Walk;
                        bool changed=model.Accept(frame,generation);
                        if (changed)
                        {
                            var opened=openResource;
                            var position=Viewport.VerticalOffset;
                            var restoreFocus=!baseline && selection?.Root==model.Walk?.Root?PreserveQuestFocus(detail):null;
                            if (model.StockChanges is { } changes) UpdateStock(changes);
                            else
                            {
                                updating=true;
                                if (baseline) {questView=new();layer=QuestLayer.All;knownTasks.Clear();routes.Clear();search.Clear();menu.Reset();ResetPicker();}
                                Populate();
                                if (baseline) menu.Reset();
                                updating=false;
                                Filter();
                            }
                            if (!baseline)
                            {
                                if (opened is { } key && selection!=null && ReferenceEquals(selection,model.Walk)
                                    && visibleSources.Contains(key)) Atlas(key,true);
                                restoreFocus?.Invoke();
                                Viewport.ScrollToVerticalOffset(position);
                            }
                        }
                        if (!ReferenceEquals(model.Latest,frame)) throw new InvalidDataException("已作廢的當局批次。");
                        RefreshSource();
                        state.Text=$"當局同步中 · {(original==null?"場景":"場景類型")} #{frame.Scene}　最後有效 {DateTime.Now:HH:mm:ss}";
                        coverage.Text=LiveCoverage(frame,query);
                        identity.Text=$"{RoleNames.Hero(frame.Hero)} #{frame.Hero}　槽 {frame.Slot?.ToString()??"未知"}　"+
                            (frame.Port>0?WorldPorts.Name(frame.Port):"海上")+"　"+
                            (frame.TracingTask is >0?$"追蹤 #{frame.TracingTask}":"未指定或未核對追蹤");
                    }
                    await Task.Delay(1200,mine.Token);
                }
            }
            catch (OperationCanceledException) when (mine.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or
                UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
            {
                if (lifetime!=mine) return;
                Clear(original==null?"已斷線　請確認遊戲場景、版本及攻略模組，再重新連線。":"原版當局讀取中斷，請重新連線。");
                start.Content="繼續同步";
            }
            finally
            {
                if (lifetime==mine) {feed=null;lifetime=null;source.IsEnabled=true;}
            }
        }
        Filter();
    }
}
