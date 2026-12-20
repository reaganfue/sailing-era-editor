using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static FrameworkElement PathBrowser(WorldCatalog c,Action<AtlasKey,bool> atlas)
    {
        var s=DiscoveryCatalog.Current.Stories;
        var heroes=Enumerable.Range(151,5).ToArray();
        var type=Menu("判讀類別",new[]{"成敗出口","匯合","多組事件","主角條件","隱藏條件","追加內容","結局"});
        var hero=Menu("判讀主角",heroes.Select(i=>$"{RoleNames.Hero(i)} #{i}").Prepend("全部主角").ToArray());
        var ids=s.Dlc.Keys.Order().ToArray();
        var dlc=Menu("判讀追加內容",ids.Select(i=>$"DLC #{i}　{s.Dlc[i]}").Prepend("全部追加內容").ToArray());
        var selector=Split(Note("依明示的 DLC 編號篩選"),dlc,32);
        var search=new TextBox();
        AutomationProperties.SetName(search,"搜尋分支證據");
        var targets=Menu("判讀對象",Array.Empty<FactOption>());
        var count=Note("");
        var body=new StackPanel();
        var root=Stack(Split(Stack(Note("判讀類別"),type),Stack(Note("限定明示主角或結局鍵"),hero)),selector,
            Split(Stack(Note("搜尋名稱、#編號或原鍵"),search),Stack(count,targets),40),body);
        type.SelectedIndex=hero.SelectedIndex=0;
        var nodes=s.Captions.Keys.Concat(s.Events.Values.Select(e=>new StoryNode(e.Source,e.Id))).ToArray();
        StoryEvent? Event(StoryNode n)=>s.Events.GetValueOrDefault((n.Kind,n.Id));
        IEnumerable<StoryCondition> Groups(StoryNode n)=>c.Graph.Out(n).Where(e=>!e.Candidate)
            .Select(e=>c.Clause(e.To)).OfType<StoryCondition>();
        bool Parameter(StoryNode n,int code,int id=0)=>Groups(n).Any(g=>g.Aligned &&
            Enumerable.Range(0,g.Types.Length).Any(i=>g.Types[i]==code && (id==0 || g.Param[i]==id)));
        bool Ending(StoryNode n,int id)=>n.Kind=="任務事件" && Event(n)?.Action==$"GameFinish_{id}";
        bool Match(StoryNode n)=>type.SelectedItem switch
        {
            "成敗出口"=>n.Kind=="選項" && c.Graph.Out(n).Any(e=>e.Relation is "成功出口" or "失敗出口"),
            "匯合"=>n.Kind=="對話段" && c.Graph.In(n).Count(e=>!e.Candidate && e.From.Kind=="選項" &&
                e.Relation is "成功出口" or "失敗出口")>1,
            "多組事件"=>Event(n)?.Conditions.Length>1,
            "主角條件"=>Parameter(n,33),
            "隱藏條件"=>n.Kind=="選項" && c.Graph.Out(n).Any(e=>e.Relation=="隱藏條件"),
            "追加內容"=>Parameter(n,110),
            "結局"=>heroes.Any(i=>Ending(n,i)),
            _=>false
        };
        void Select()
        {
            body.Children.Clear();
            if (targets.SelectedItem is not FactOption selected)
            {
                string empty=type.SelectedItem is "隱藏條件" && !nodes.Any(Match) && s.LinkError==null?
                    "本版選項沒有明示隱藏條件。可改查主角條件、追加內容及多組事件，仍可能有其他限制。":"無符合的判讀對象。";
                body.Children.Add(Note(s.LinkError??s.EventError??empty));
                return;
            }
            var node=selected.Node;
            if (type.SelectedItem is "結局" && Event(node) is { } ev)
            {
                int id=heroes.Single(i=>Ending(node,i));
                string result=s.Actions.TryGetValue(ev.Action,out var action)?
                    (action.Type==26?"結尾動畫　":"")+action.Caption:"動作缺鍵，停止推論";
                body.Children.Add(Note($"{RoleNames.Hero(id)}　·　{ev.Action} → {result}\n是否達成未核對。結局鍵不能證明曾經播放或已走哪條路。",Dark));
            }
            foreach (var g in Groups(node)) body.Children.Add(Note(g.Describe(s)));
            var walk=new StoryWalk(node);
            var panel=new StackPanel();
            void Refresh()
            {
                panel.Children.Clear();
                panel.Children.Add(Flow(c,walk,Refresh,atlas));
            }
            Refresh();
            body.Children.Add(panel);
        }
        bool updating=false;
        StoryNode[] category=[];
        void Filter(bool reset=false)
        {
            if (updating) return;
            updating=true;
            string query=search.Text.Trim();
            int id=hero.SelectedIndex>0?heroes[hero.SelectedIndex-1]:0;
            bool Fits(StoryNode n)=>id==0 || (type.SelectedItem is "結局"?Ending(n,id):Parameter(n,33,id));
            var rows=category.Where(Fits).Where(n=>dlc.SelectedIndex<=0 || Parameter(n,110,ids[dlc.SelectedIndex-1])).Select(n=>new FactOption(n,c.Caption(n)+" "+Event(n)?.Action))
                .Where(x=>query.StartsWith('#')?query==$"#{x.Node.Id}":x.Title.Contains(query,StringComparison.OrdinalIgnoreCase)
                    || Groups(x.Node).Any(g=>g.Key.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
            count.Text=$"判讀對象　{rows.Length} 筆";
            int keep=!reset && targets.SelectedItem is FactOption prior?Array.IndexOf(rows,prior):-1;
            targets.ItemsSource=rows;
            targets.SelectedIndex=rows.Length==0?-1:Math.Max(keep,0);
            updating=false;
            if (keep<0) Select();
        }
        void Reset()
        {
            updating=true;
            hero.SelectedIndex=0;
            search.Clear();
            selector.Visibility=type.SelectedItem is "追加內容"?Visibility.Visible:Visibility.Collapsed;
            dlc.SelectedIndex=0;
            category=nodes.Where(Match).OrderBy(n=>n.Id).ToArray();
            updating=false;
            Filter(true);
        }
        targets.SelectionChanged+=(_,_)=>{if (!updating) Select();};
        type.SelectionChanged+=(_,_)=>Reset();
        dlc.SelectionChanged+=(_,_)=>Filter();
        hero.SelectionChanged+=(_,_)=>Filter();
        search.TextChanged+=(_,_)=>Filter();
        Reset();
        return root;
    }
}
