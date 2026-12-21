using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private sealed record FlowOption(string Title,StoryMove Move)
    {
        public override string ToString()=>Title;
    }
    private sealed record FactOption(StoryNode Node,string Title)
    {
        public override string ToString()=>Title;
    }
    private sealed record Impact(string Title,StoryEdge[] Route)
    {
        public override string ToString()=>Title;
    }

    // 連線端點跟著版面尺寸計算，縮放後仍接在每個節點中央。
    private sealed class Fork(int count,bool merge):FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            double mid=ActualWidth/2,near=merge?ActualHeight:0,far=ActualHeight-near,y=ActualHeight/2;
            var pen=new Pen(Ink("#70AAA8"),1.5);
            dc.DrawLine(pen,new(mid,near),new(mid,y));
            for (int i=0;i<count;i++)
            {
                double x=(i+0.5)*ActualWidth/count;
                dc.DrawLine(pen,new(mid,y),new(x,y));
                dc.DrawLine(pen,new(x,y),new(x,far));
                dc.DrawEllipse(Ink(Teal),null,new(x,far),2.8,2.8);
            }
        }
    }

    private static StoryNode? StoryStart(WorldCatalog catalog,WorldItem item,int group)=>item.Task?.Definition is StoryTask t?
        StoryNode.Task(t):group switch
    {
        StoryEvents=>new(item.Key.Kind,item.Key.Id),
        Persons or Companions or WorldPeople=>new("人物",item.Key.Id),
        Places=>new("港口",item.Key.Id),
        Variables=>item.Key.Kind switch
        {
            "V01" or "V02" or "V06" or "V07"=>new("人物",item.Key.Id),
            "V03" when catalog.ResolveTask(item.Key.Id) is { } tracked=>StoryNode.Task(tracked),
            "V04"=>new("線索",item.Key.Id),
            "V05"=>new("一般事件",item.Key.Id),"V08"=>new("物品",item.Key.Id),
            "V10" when WorldPorts.Locations.ContainsKey(item.Key.Id)=>new("港口",item.Key.Id),_=>null
        },
        AtlasItems=>new("物品",item.Key.Id),AtlasClues=>new("線索",item.Key.Id),
        AtlasDiscoveries=>new("發現物",item.Key.Id),AtlasMaps=>new("藏寶圖",item.Key.Id),
        AtlasTreasures or Treasures=>new("寶物",item.Key.Id),_=>null
    };

    internal static FrameworkElement Flow(WorldCatalog c,StoryWalk walk,Action refresh,Action<AtlasKey,bool> atlas,
        ISet<AtlasKey>? visibleSources=null)
    {
        var graph=c.Graph;
        var node=walk.Current;
        var body=Stack(Split(LabelText("任務流程圖　·　進階關聯查詢",17,Dark,true),Badge("唯讀查詢")));
        var tabs=new UniformGrid {Rows=1,Margin=new Thickness(0,8,0,6)};
        Button Tab(string label,Action click,bool active=false)
        {
            var b=ActionButton(label,click);
            if (active) { b.Background=Ink(Teal); b.Foreground=Brushes.White; }
            b.Padding=new Thickness(4,6,4,6);
            b.Margin=new Thickness(0,0,4,0);
            tabs.Children.Add(b);
            return b;
        }
        Tab("流程圖",()=>{ walk.Guide=walk.List=walk.Variables=false; refresh(); },!walk.Guide && !walk.List && !walk.Variables);
        Tab("等價清單",()=>{walk.List=true;walk.Guide=walk.Variables=false;refresh();},walk.List && !walk.Variables && !walk.Guide);
        Tab("相關變數",()=>{walk.Guide=false;walk.Variables=true;refresh();},walk.Variables);
        Tab("看攻略",()=>{walk.Variables=false;walk.Guide=true;refresh();},walk.Guide);
        Tab("上一步",()=>{walk.Return(walk.Path.Count-1);refresh();}).IsEnabled=walk.Path.Count>0;
        body.Children.Add(tabs);
        if (!walk.Root.IsTask && walk.Path.Count==0)
        {
            var related=graph.Dependents(walk.Root,includeSources:true).Select(r=>new Impact(c.Caption(r[0].From)+"　"+
                string.Join(" › ",r.Select(e=>e.Label+" "+e.To)),r)).ToArray();
            if (related.Length>0)
            {
                var combo=Menu("相依任務",related);
                combo.SelectionChanged+=(_,_)=>
                {
                    if (combo.SelectedItem is not Impact hit) return;
                    walk.Origin=hit.Route[0].From;
                    foreach (var edge in hit.Route.Reverse())
                    {
                        walk.Move(new(edge,true));
                        if (walk.Current.IsGoal || walk.Current.Kind=="選項") break;
                    }
                    refresh();
                };
                body.Children.Add(Split(Note($"相依任務　{related.Length} 條"),combo,25));
            }
        }
        void Visit(StoryMove move)
        {
            if (move.Edge.Candidate || walk.Repeat(move.Node)) return;
            walk.Move(move);
            refresh();
        }
        if (walk.Path.Count>0)
        {
            var crumbs=new WrapPanel();
            int depth=0;
            foreach (var n in new[]{walk.Root}.Concat(walk.Path.Select(m=>m.Node)).SkipLast(1))
            {
                int go=depth++;
                crumbs.Children.Add(ActionButton(n+"　›",()=>{walk.Return(go);refresh();},true));
            }
            body.Children.Add(crumbs);
        }
        if (walk.Origin is { } origin) body.Children.Add(Note("所屬任務　"+c.Caption(origin)));
        body.Children.Add(Line(Note("目前節點　"+c.Caption(node),Teal)));
        var status=c.Status(node);
        body.Children.Add(Note(status.Summary+"\n"+status.Evidence,Dark));
        if (node.IsTask)
            foreach (bool previous in new[]{true,false})
                foreach (var (edge,depth,joined) in graph.Chain(node,previous))
                {
                    string side=previous?"被引用":"後續關聯";
                    if (edge.Evidence.Contains("對話完成狀態")) side+="（條件引用，先後未核對）";
                    body.Children.Add(Note($"{side} · 第 {depth+1} 層　{c.Caption(edge.From)} → {c.Caption(edge.To)}"+
                        (joined?"　匯合或重訪":"")+"\n"+edge.Evidence));
                }
        if (walk.Path.LastOrDefault() is { } via) body.Children.Add(Note(via.Label+"　"+via.Edge.Evidence));
        if (c.Clause(node) is { } value) body.Children.Add(Note(value.Describe(DiscoveryCatalog.Current.Stories),Dark));
        if (DiscoveryCatalog.Current.Stories.Events.TryGetValue((node.Kind,node.Id),out var ev))
            body.Children.Add(Note(ev.Location));
        if (walk.Guide)
        {
            body.Children.Add(Line(LabelText("下一步",16,Teal,true)));
            var goals=node.IsTask?c.CurrentGoals(node).ToArray():new[]{node};
            if (status.Done==true) body.Children.Add(Note("已記錄完成，交付與領獎另查。回查任務簿和後續紀錄。",Teal));
            else if (goals.Length==0)
                body.Children.Add(Note("目前沒有能唯一核對的啟用目標。請核對任務簿、指定主角及前置對話。"));
            foreach (var step in goals)
            {
                var goal=c.Objective(step);
                var verdict=c.Status(step);
                body.Children.Add(Note(c.Caption(step)+"　"+verdict.Summary,Dark));
                if (verdict.Active!=true || verdict.Done==true)
                    body.Children.Add(Note("先核對這一步是否正在進行。僅列設定，避免重複交付。"));
                if (goal!=null && goal.Port!=0)
                    body.Children.Add(Note((goal.Port==c.StoryPort?"已在追蹤港口　":"追蹤港口　")+WorldPorts.Name(goal.Port)+
                        "　#"+goal.Port+"。抵達後確認設施及在隊人物。",Teal));
                foreach (var need in c.Supplies(step))
                    body.Children.Add(Note(c.Caption(new("物品",need.Item))+"　"+need.Describe(),Dark));
                var facts=graph.Facts(step).Where(e=>!e.Candidate && e.From.Kind!="獎勵").ToArray();
                foreach (var person in facts.Where(e=>e.To.Kind=="人物").DistinctBy(e=>e.To))
                {
                    var ports=DiscoveryCatalog.Current.Locations.People.GetValueOrDefault(person.To.Id)?.Ports??[];
                    body.Children.Add(Note(person.Label+"　"+c.Caption(person.To)+"　"+string.Join("、",ports.Select(WorldPorts.Name))));
                }
                foreach (var resource in facts.Select(e=>e.To.Atlas).OfType<AtlasKey>().Distinct())
                {
                    var db=DiscoveryCatalog.Current.Atlas;
                    if (!db.Entries.TryGetValue(resource,out var entry)) continue;
                    body.Children.Add(Note("取得與探索　"+entry.Title+"　"+db.Evidence(resource),Teal));
                    foreach (var source in Routes(db,entry).Take(3)) body.Children.Add(Note(SourceText(source,c,true)));
                    if (db.Points.TryGetValue(entry.Target??resource,out var point))
                        body.Children.Add(Note($"航行座標 {SailingCoordinates.Format(point.X,point.Z)}　·　同版設定　·　世界座標 X {point.X:R}　Z {point.Z:R}　海圖格 {point.Column}，{point.Line}"));
                    else body.Children.Add(Note("未核對固定座標，請依文字來源查閱。"));
                    visibleSources?.Add(resource);
                    body.Children.Add(ActionButton("查來源 #"+resource.Id,()=>atlas(resource,false),true));
                }
                body.Children.Add(Note("回查　自然推進後核對目標旗標、庫存和下一組。仍未觸發時，分別檢查對話、月份、重入及跨日。"));
            }
            body.Children.Add(Note("點「相關變數」核對本步依據。追蹤位置不保證可觸發，請先確認任務簿。"));
            return Card(body);
        }
        if (walk.Variables)
        {
            body.Children.Add(Note("關聯對象　·　條件、角色、目的地及結果分列"));
            var facts=graph.Facts(node).ToArray();
            var targets=facts.Select(e=>e.To).Distinct().Select(n=>new FactOption(n,c.Caption(n))).ToArray();
            var choose=Menu("關聯對象",targets);
            choose.SelectedItem=targets.FirstOrDefault(t=>t.Node==walk.Focus);
            var extra=new StackPanel();
            void Inspect()
            {
                extra.Children.Clear();
                visibleSources?.Clear();
                if (choose.SelectedItem is not FactOption target) return;
                var n=target.Node;
                walk.Focus=n;
                foreach (var e in facts.Where(f=>f.To==n))
                    extra.Children.Add(Note($"{e.From}　→　{e.Label}　{e.Evidence}",Dark));
                foreach (var v in c.Variables.Where(v=>v.Id==n.Id && n.Kind switch
                {
                    "物品"=>v.Code=="V08","人物"=>v.Code is "V01" or "V02" or "V06" or "V07",
                    "港口"=>v.Code=="V10","線索"=>v.Code is "V04" or "當局線索","一般事件"=>v.Code=="V05",_=>false
                })) extra.Children.Add(Note($"{v.Code}　{v.Name}　{v.Original?.ToString()??"未核對"}　{v.Source}"));
                if (n.Atlas is { } key && DiscoveryCatalog.Current.Atlas.Entries.ContainsKey(key))
                {
                    visibleSources?.Add(key);
                    extra.Children.Add(Note(c.ResourceState(key),Dark));
                    extra.Children.Add(ActionButton("查看物品來源",()=>atlas(key,false)));
                }
            }
            choose.SelectionChanged+=(_,_)=>Inspect();
            body.Children.Add(choose);
            body.Children.Add(extra);
            Inspect();
            foreach (var e in facts) body.Children.Add(Note($"{e.Label}　{c.Caption(e.To)}　{e.Evidence}"));
            return Card(body);
        }
        string State(StoryNode n)
        {
            var s=c.Status(n);
            return s.Done==true?"已完成":s.Active==true?"啟用中":s.Trigger;
        }
        string Name(StoryMove m)=>m.Label+"　"+c.Caption(m.Node)+"　"+State(m.Node)+(walk.Repeat(m.Node)?"　已在路徑":"");
        var moves=graph.Moves(node).ToArray();
        var choices=moves.Where(m=>!m.Edge.Candidate && !walk.Repeat(m.Node)).Select(m=>new FlowOption(Name(m),m)).ToArray();
        if (choices.Length>0)
        {
            var choose=Menu("分支與步驟",choices);
            choose.SelectionChanged+=(_,_)=>{if (choose.SelectedItem is FlowOption f) Visit(f.Move);};
            body.Children.Add(Split(Note("分支與步驟"),choose,22));
        }
        body.Children.Add(Note("箭頭表示資料引用方向。目標按設定組序排列，同組、出口及獎勵不代表已選或已領取。"));
        if (!walk.List)
        {
            var zoom=new Slider {Minimum=0.75,Maximum=1.6,Value=walk.Zoom,TickFrequency=0.05,Width=130};
            AutomationProperties.SetName(zoom,"流程縮放");
            var chart=new StackPanel {LayoutTransform=new ScaleTransform(walk.Zoom,walk.Zoom)};
            void Scale(){walk.Zoom=zoom.Value;chart.LayoutTransform=new ScaleTransform(walk.Zoom,walk.Zoom);}
            zoom.ValueChanged+=(_,_)=>Scale();
            body.Children.Add(Split(Note("任務鏈　·　點節點展開下一層"),zoom));
            var scroll=new ScrollViewer {HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=chart};
            body.Children.Add(scroll);
            void Block(IEnumerable<StoryMove> source,bool before)
            {
                var rows=source.ToArray();
                if (rows.Length==0) return;
                if (before) chart.Children.Add(Note("引用本節點　·　來源與前置候選"));
                var fork=new Fork(rows.Length,before){Height=26};
                if (!before) chart.Children.Add(fork);
                var grid=new UniformGrid {Columns=rows.Length};
                foreach (var m in rows)
                {
                    var b=ActionButton("",()=>Visit(m));
                    var caption=State(m.Node)+"　"+c.Caption(m.Node);
                    b.Content=Stack(LabelText(m.Edge.Label,12,Teal,true),Note((caption.Length>64?caption[..64]+"…":caption)+(walk.Repeat(m.Node)?"　↺ 已在路徑":""),Dark));
                    b.ToolTip=caption;
                    b.Background=Ink(m.Node.IsGoal?"#E2F4F0":"#F0F4F7");
                    b.Width=190;
                    b.Margin=new Thickness(3);
                    b.Padding=new Thickness(7,5,7,5);
                    b.IsEnabled=!m.Edge.Candidate && !walk.Repeat(m.Node);
                    AutomationProperties.SetName(b,Name(m));
                    grid.Children.Add(b);
                }
                chart.Children.Add(grid);
                if (before) chart.Children.Add(fork);
            }
            Block(moves.Where(m=>m.Reverse),true);
            var center=Badge(node.ToString(),"#FFFFFF",Teal);
            center.HorizontalAlignment=HorizontalAlignment.Center;
            chart.Children.Add(center);
            Block(moves.Where(m=>!m.Reverse),false);
        }
        else
            foreach (var m in moves)
            {
                var b=ActionButton(Name(m),()=>Visit(m),true);
                b.IsEnabled=!walk.Repeat(m.Node) && !m.Edge.Candidate;
                body.Children.Add(Line(Stack(b,Note(m.Edge.Evidence))));
            }
        if (moves.Length==0) body.Children.Add(Note("尚無可核對的後續。"));
        return Card(body);
    }
}
