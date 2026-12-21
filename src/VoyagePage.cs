using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static FrameworkElement VoyageBrowser(WorldCatalog catalog,SaveFile file,
        Action<AtlasKey,bool> followAtlas,Action<int> followPerson)
    {
        var plan=new VoyagePlan(file);
        var ports=WorldPorts.Locations.Values.OrderBy(p=>p.Id).ToArray();
        var origin=Menu("航程起點",ports.Select(p=>p.ToString()).Prepend("本槽所在位置").ToArray());
        var fleet=Menu("比較船艦",plan.Ships.Select(s=>$"{s.Name} #{s.Guid}").Prepend("全船隊").ToArray());
        var deadline=NumberInput("自訂剩餘日數",0);
        deadline.Text="";
        origin.SelectedIndex=fleet.SelectedIndex=0;
        var basis=Note("",Dark);
        var result=Stack();
        var scope=Menu("航程目標範圍",new[]{"本槽啟用中","全部設定與本槽委託"});
        scope.SelectedIndex=0;
        var filter=new TextBox { Padding=new Thickness(6),Height=36 };
        AutomationProperties.SetName(filter,"搜尋航程目標");
        var choices=VoyageTarget.Choices(catalog).OrderByDescending(t=>t.Active).ThenBy(t=>t.Task.Id).ToArray();
        var selectedGoals=new List<VoyageTarget>();
        var order=new List<int>();
        var list=Stack();
        StoryWalk? walk=null;
        int? portMap=null;
        void Filter()
        {
            list.Children.Clear();
            var unavailable=new[]{"任務","任務設定","分支與目標","任務期限"}
                .Where(key=>catalog.Scanned.GetValueOrDefault(key)==null).Select(key=>key+"未核對").ToList();
            if (catalog.Local==null) unavailable.Add("委託設定未核對");
            if (unavailable.Count>0) list.Children.Add(Note(string.Join("、",unavailable)+"。只列可核對來源。","#97501B"));
            string q=filter.Text.Trim();
            var matches=choices.Where(t=>(scope.SelectedIndex==1 || t.Active) &&
                (q.StartsWith('#') ? q=="#"+t.Goal.Id || q=="#"+t.Task.Id || q=="#"+t.Port :
                    t.Title.Contains(q,StringComparison.OrdinalIgnoreCase) ||
                    t.Port>0 && WorldPorts.Name(t.Port).Contains(q,StringComparison.OrdinalIgnoreCase))).ToArray();
            if (matches.Length==0 && unavailable.Count==0) list.Children.Add(Note("未找到可核對的目標。可切至全部設定查閱。"));
            const int pageSize=20;
            int start=0;
            void More()
            {
                foreach (var target in matches.Skip(start).Take(pageSize))
                {
                    string port=target.Port>0?WorldPorts.Name(target.Port):"目的地未核對";
                    var text=Note((target.Active?"進行中":"設定參考")+$" · {port}　"+target.Title,Dark);
                    text.MaxWidth=520;
                    var box=new CheckBox {Content=text,IsChecked=selectedGoals.Contains(target),Margin=new Thickness(0,3,0,4)};
                    AutomationProperties.SetName(box,$"航程目標 #{target.Goal.Id}");
                    box.Checked+=(_,_)=>{ selectedGoals.Add(target); Refresh(); };
                    box.Unchecked+=(_,_)=>{ selectedGoals.Remove(target); Refresh(); };
                    list.Children.Add(box);
                }
                start+=pageSize;
                if (start<matches.Length)
                {
                    int index=list.Children.Count;
                    var more=ActionButton($"更多目標（還有 {matches.Length-start} 筆）",()=>
                    {
                        list.Children.RemoveAt(index);
                        More();
                    });
                    list.Children.Add(more);
                }
            }
            More();
        }
        void Cancel()
        {
            selectedGoals.Clear();
            order.Clear();
            portMap=null;
            walk=null;
            origin.SelectedIndex=fleet.SelectedIndex=scope.SelectedIndex=0;
            filter.Clear();
            deadline.Clear();
            Filter();
            Refresh();
        }
        void Refresh()
        {
            result.Children.Clear();
            var selected=fleet.SelectedIndex>0?plan.Ships[fleet.SelectedIndex-1]:null;
            basis.Text=plan.Basis(selected);
            int? days=null;
            if (!string.IsNullOrWhiteSpace(deadline.Text))
            {
                if (!TryReadNumber(deadline,out int value) || value<0)
                {
                    result.Children.Add(Note("剩餘日數請填非負整數，或留空只看任務期限。","#97501B"));
                    return;
                }
                days=value;
            }
            if (days!=null) result.Children.Add(Note("自訂期限　"+VoyagePlan.Limit(catalog.StoryDate,days,null),Teal));
            if (walk!=null)
            {
                result.Children.Add(ActionButton("返回港序",()=>{walk=null;Refresh();}));
                result.Children.Add(Flow(catalog,walk,Refresh,followAtlas));
                return;
            }
            var groups=selectedGoals.Where(t=>t.Block=="").GroupBy(t=>t.Port).ToDictionary(g=>g.Key,g=>g.ToArray());
            var blocked=selectedGoals.Where(t=>t.Block!="").ToArray();
            if (blocked.Length>0) groups.Add(-1,blocked);
            order.RemoveAll(p=>!groups.ContainsKey(p));
            foreach (int p in groups.Keys.Where(p=>p>0 && !order.Contains(p))) order.Add(p);
            if (selectedGoals.Count==0)
            {
                result.Children.Add(Note("尚未選取目標。勾選後依港口編號合併，保留跨搜尋的選擇。"));
                return;
            }

            var start=origin.SelectedIndex>0?ports[origin.SelectedIndex-1]:null;
            var position=start==null?plan.Origin:(start.X,start.Z);
            var wind=start==null?plan.Weather:null;
            string Port(int id)=>$"{WorldPorts.Name(id)} #{id}";
            string Path(int[] ids)=>ids.Length==0?"沒有已核對的站點":
                string.Join(" → ",ids.Select(Port))+"　·　"+VoyagePlan.Total(position,ids);
            var urgent=order.OrderBy(p=>groups[p].Min(t=>t.Remaining)??int.MaxValue).ToArray();
            var summary=Stack(LabelText($"已選 {selectedGoals.Count} 個目標　·　{order.Count} 站",17,Dark,true),
                Note("目前港序　"+Path(order.ToArray()),Dark),Note("依倒數優先　"+Path(urgent),Teal),
                Note("僅依已知倒數排序，未知排後。直線未避開陸地與繞行，只有起始海域可對照當下風向。"));
            if (groups.ContainsKey(0) || selectedGoals.Any(t=>t.Block.Length>0))
                summary.Children.Add(Note("無法確認整趟可行，請查看各站卡點。","#97501B"));
            var materials=VoyagePlan.Materials(selectedGoals.Where(t=>t.Block=="").Select(t=>t.Goal)
                .Distinct().SelectMany(catalog.Supplies)).ToArray();
            if (materials.Length>0)
                summary.Children.Add(Line(Note("全程待備　·　同目標只算一次，依容器核對\n"+string.Join("\n",materials),Dark)));
            result.Children.Add(Card(summary,12));
            foreach (int p in order.Concat(groups.Keys.Where(id=>id<=0)))
            {
                var targets=groups[p];
                int i=order.IndexOf(p);
                var station=Stack();
                if (p<0) station.Children.Add(LabelText("未排入行程　·　僅供回查",16,Dark,true));
                else if (p==0) station.Children.Add(LabelText("目的地未核對　·　未排入港序",16,Dark,true));
                else
                {
                    var place=WorldPorts.Locations[p];
                    var head=LabelText($"第 {i+1} 站　{Port(p)}　·　{targets.Length} 個目標",16,Dark,true);
                    var actions=new WrapPanel();
                    actions.Children.Add(ActionButton($"定位 #{p}",()=>{portMap=portMap==p?null:p;Refresh();},true));
                    if (i>0) actions.Children.Add(ActionButton($"提前 #{p}",()=>
                    {
                        (order[i],order[i-1])=(order[i-1],order[i]);
                        Refresh();
                    },true));
                    station.Children.Add(Split(head,actions));
                    station.Children.Add(Note(position is { } from ? VoyagePlan.Segment(from,(place.X,place.Z),wind) :
                        "起點未核對，無法比較首段距離。"));
                    position=(place.X,place.Z);
                    wind=null;
                    if (portMap==p)
                    {
                        var point=ChartArea.AtPort(p,1);
                        station.Children.Add(Note($"{place.Name}出港點　{SailingCoordinates.Format(place.X,place.Z)}　X {place.X}　Z {place.Z}　·　金色定位，北方在上",Teal));
                        station.Children.Add(AtlasPlot(DiscoveryCatalog.Current.Atlas,new(0,place.X,place.Z,point.X,point.Y)));
                    }
                }
                if (p>0)
                {
                    int? limit=targets.Select(t=>t.Remaining).Append(days).Min();
                    station.Children.Add(Note(VoyagePlan.Window(targets.Select(t=>t.Months).ToArray(),catalog.StoryDate,limit),Teal));
                }
                foreach (var t in targets)
                {
                    station.Children.Add(Line(Note(t.Title,Dark)));
                    if (t.Block!="") station.Children.Add(Note(t.Block,"#97501B"));
                    else
                    {
                        station.Children.Add(Note((t.Active?"本槽啟用":"設定參考，請核對觸發及互斥")+"　"+
                            VoyagePlan.Limit(catalog.StoryDate,t.Remaining,t.Configured)));
                        foreach (var material in catalog.Supplies(t.Goal)) station.Children.Add(Note(material.Describe()));
                    }
                    var links=new WrapPanel();
                    links.Children.Add(ActionButton($"查看分支 #{t.Goal.Id}",()=>
                    {
                        var task=StoryNode.Task(t.Task);
                        walk=new StoryWalk(task);
                        if (catalog.Graph.Out(task).FirstOrDefault(e=>e.To==t.Goal && !e.Candidate) is { } edge)
                            walk.Move(new(edge));
                        Refresh();
                    },true));
                    if (t.Task.Person is { } person)
                        links.Children.Add(ActionButton($"人物 {person.Name} #{person.Id}",()=>followPerson(person.Id),true));
                    links.Children.Add(ActionButton($"移除目標 #{t.Goal.Id}",()=>{selectedGoals.Remove(t);Filter();Refresh();},true));
                    station.Children.Add(links);
                }
                result.Children.Add(Card(station,12));
            }
        }
        scope.SelectionChanged+=(_,_)=>Filter();
        filter.TextChanged+=(_,_)=>Filter();
        Filter();
        origin.SelectionChanged+=(_,_)=>Refresh();
        fleet.SelectionChanged+=(_,_)=>Refresh();
        deadline.TextChanged+=(_,_)=>Refresh();
        Refresh();
        return Stack(Card(Stack(Split(Stack(Note("起點"),origin),Split(Stack(Note("比較船艦"),fleet),
            Stack(Note("自訂剩餘日數"),deadline),60),40),Line(basis)),12),
            Card(Stack(Split(Stack(Note("任務來源"),scope),Stack(Note("搜尋目標、港名或 #編號"),filter),42),
                new ScrollViewer {Content=list,MaxHeight=125,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},
                ActionButton("取消規劃",Cancel,true)),12),result);
    }
}
