using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SailingEra;

public partial class BridgeWindow
{
    private sealed class QuestView
    {
        internal StoryNode Root,Focus,Selected;
        internal (string Kind,StoryNode Target)? Branch;
        internal bool List,Manual;
    }

    private static DrawingBrush QuestDots()
    {
        var tile=new Rect(0,0,13,13);
        var dots=new DrawingBrush(new GeometryDrawing(Ink("#C7DDE6"),null,
            new EllipseGeometry(new Point(6,6),.7,.7)))
        {
            TileMode=TileMode.Tile,Viewport=tile,Viewbox=tile,
            ViewportUnits=BrushMappingMode.Absolute,ViewboxUnits=BrushMappingMode.Absolute
        };
        dots.Freeze();
        return dots;
    }

    private static FrameworkElement QuestSop(WorldCatalog c,StoryNode root,WorldItem? item,int level,Action back,
        QuestView view,StoryNode? focus=null,HashSet<(StoryNode Step,AtlasKey Point)>? openCharts=null)
    {
        var task=c.Definition(root);
        var status=c.Status(root);
        var goals=task?.GoalIds.Select(id=>StoryNode.Goal(task.Dynamic,id)).Distinct().ToArray()??[];
        var done=goals.Where(n=>c.Proofs.GetValueOrDefault(n) is {Done:true,Conflict:false}).ToHashSet();
        var active=status is {Active:true,Done:not true}?c.CurrentGoals(root).ToHashSet():[];
        var visible=goals.Where(n=>level==2 || active.Contains(n) || done.Contains(n)).ToArray();
        var guides=visible.ToDictionary(n=>n,n=>c.GuideStep(root,n,level));
        foreach (var n in visible)
            if (guides[n].Title==task?.Name && c.Objective(n) is {Detail.Length:>0})
                guides[n]=guides[n] with {Title=ObjectiveText(c,n)};
        var links=c.Graph.Out(root).Where(e=>level==2 && e.Relation=="接任務關聯" && !e.Candidate)
            .ToLookup(e=>e.OriginStep);
        var preparations=visible.Where(active.Contains).ToDictionary(n=>n,n=>c.QuestPreparation(root,n,level));
        bool Unknown(StoryNode n)=>c.Objective(n)==null ||
            !c.Proofs.TryGetValue(n,out var proof) || proof.Conflict || proof is {Active:null,Done:null};
        string progress=done.Count==0 && active.Count==0?$"{status.Progress}　·　步驟未讀到":
            $"{status.Progress}　·　已完成 {done.Count} 步";
        var close=ActionButton("返回任務列表",back,true);
        AutomationProperties.SetAutomationId(close,$"QuestBack-{root}");
        var body=Stack(Split(Stack(LabelText(string.Join(" · ",new[]{task?.Category,task?.Chapter,task?.Person?.Name}
            .Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct()),12,Muted),LabelText(QuestName(c,root,item),19,Dark,true)),close));
        var frame=Stack();
        var selected=new ContentControl {HorizontalContentAlignment=HorizontalAlignment.Stretch};
        if (view.Root!=root || view.Focus!=(focus??root))
        {
            view.Root=root;
            view.Focus=focus??root;
            view.Selected=guides.ContainsKey(view.Focus)?view.Focus:default;
            view.Branch=null;
            view.Manual=view.Selected!=default;
        }
        var diagram=new ContentControl {HorizontalContentAlignment=HorizontalAlignment.Stretch};
        var nodes=new Dictionary<StoryNode,Border>();
        Button? selectedBranch=null;
        Action? restoreBranch=null;
        var chart=new Button {Content="節點圖"};
        var list=new Button {Content="清單"};
        chart.Click+=(_,_)=>Render(false);
        list.Click+=(_,_)=>Render(true);
        var toggle=new StackPanel {Orientation=Orientation.Horizontal};
        toggle.Children.Add(chart);
        toggle.Children.Add(list);
        var label=LabelText("任務鏈　·　任務流程圖",15,Dark,true);
        frame.Children.Add(Split(label,toggle,0,4));
        frame.Children.Add(Badge(progress));
        if (active.Count==0)
            frame.Children.Add(Note(status.Done==true?"這項任務已完成。交付與領獎紀錄可另外核對。":
                "未讀到可確認的目前步驟。請在遊戲中核對接取狀態。",Dark));
        if (active.Count>1) frame.Children.Add(Note($"目前有 {active.Count} 個目標，可分別查看進度。",Teal));
        if (focus is { } f && f!=root && (level==2 || active.Contains(f) || done.Contains(f)))
            frame.Children.Add(Note("正在查看　"+(f.IsGoal?ObjectiveText(c,f):c.Caption(f))+"　·　選取不會改變遊戲進度。"));
        frame.Children.Add(diagram);
        body.Children.Add(Line(Card(frame,13)));
        body.Children.Add(Line(selected));
        foreach(string row in c.ArchiveNotes(task,level)) body.Children.Add(Line(Note(row,Dark)));
        if (visible.Length==0)
        {
            view.Branch=null;
            toggle.Visibility=Visibility.Collapsed;
            return body;
        }
        if (!guides.ContainsKey(view.Selected) || !view.Manual)
        {
            view.Branch=null;
            view.Manual=false;
            view.Selected=visible.FirstOrDefault(active.Contains,visible.LastOrDefault(done.Contains,visible[0]));
        }
        Render(view.List);
        return body;

        void Select(StoryNode n,bool manual=true)
        {
            if (selectedBranch!=null)
            {
                selectedBranch.Background=Brushes.White;
                selectedBranch.BorderBrush=Ink("#BCD3DB");
                selectedBranch=null;
            }
            view.Selected=n;
            view.Branch=null;
            view.Manual=manual;
            foreach (var (step,box) in nodes)
            {
                box.BorderBrush=Ink(step==n?Teal:active.Contains(step)?"#D49528":"#FFFFFF");
                box.BorderThickness=new Thickness(step==n?2:1);
            }
            var plan=c.QuestStep(root,n,level);
            var guide=guides[n];
            var panel=Stack(LabelText("選取步驟　 /　 "+guide.Title,14,Teal,true));
            string act=done.Contains(n)?"✓ 已完成　"+ObjectiveText(c,n):
                active.Contains(n)?"目前步驟　·　現在做　"+guide.Action:"流程預覽　"+guide.Action;
            panel.Children.Add(Note(act,Dark));
            if (plan.Position!="") panel.Children.Add(Note(plan.Position,Teal));
            if (plan.Detail!="" && plan.Detail!=guide.Action) panel.Children.Add(Note(plan.Detail,Dark));
            if (guide.Completion!="") panel.Children.Add(Note(guide.Completion));
            var facts=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Margin=new Thickness(0,8,0,6)};
            void Fact(string name,string value)
            {
                var box=Card(Stack(LabelText(name,12,Muted),Note(value,Dark)),9);
                box.Background=Ink("#F2F6F8");
                box.BorderThickness=new Thickness(0);
                box.Margin=new Thickness(0,0,6,0);
                facts.Children.Add(box);
            }
            Fact("中文變數",guide.Variable);
            Fact("目前值",guide.Value);
            Fact("判斷依據",guide.Requirement);
            panel.Children.Add(facts);
            foreach (var related in plan.Related)
            {
                if (c.Definition(related) is not {Type:2} side) continue;
                var steps=Stack();
                foreach (var id in side.GoalIds)
                {
                    var g=StoryNode.Goal(side.Dynamic,id);
                    var proof=c.Proofs.GetValueOrDefault(g);
                    bool current=proof is {Active:true,Done:not true,Conflict:false};
                    bool complete=proof is {Done:true,Conflict:false};
                    if (!current && !complete && level<2) continue;
                    string text=complete?ObjectiveText(c,g):c.GuideStep(related,g,level).Action;
                    string marker=current?"▶ 目前":complete?"✓ 已完成":Unknown(g)?"？ 待確認":"○ 後續";
                    steps.Children.Add(Note($"{marker}　{text}",current?Teal:Muted));
                }
                var sub=new Expander {Header=$"查看支線「{side.Name}」",Content=steps,Margin=new Thickness(0,6,0,0)};
                AutomationProperties.SetAutomationId(sub,$"QuestSide-{n}-{related}");
                panel.Children.Add(sub);
            }
            if (plan.Point is { } key && DiscoveryCatalog.Current.Atlas is { } atlas &&
                atlas.Points.TryGetValue(key,out var point))
            {
                var chart=new Expander {Header="查看海圖位置",Margin=new Thickness(0,6,0,0)};
                AutomationProperties.SetAutomationId(chart,$"QuestChart-{n}-{key}");
                chart.Expanded+=(_,_)=>
                {
                    chart.Content??=AtlasPlot(atlas,point,false);
                    openCharts?.Add((n,key));
                };
                chart.Collapsed+=(_,_)=>openCharts?.Remove((n,key));
                chart.IsExpanded=openCharts?.Contains((n,key))==true;
                panel.Children.Add(chart);
            }
            var more=Stack();
            var tools=new WrapPanel();
            void Inspect(string caption,Func<IEnumerable<string>> read)
            {
                var button=ActionButton(caption,()=>
                {
                    bool same=Equals(more.Tag,caption);
                    more.Children.Clear();
                    more.Tag=same?null:caption;
                    if (!same)
                        foreach (string row in read().Where(s=>s.Length>0).Distinct().DefaultIfEmpty("此步沒有可核對的其他紀錄。"))
                            more.Children.Add(Note(row,Dark));
                });
                button.Margin=new Thickness(0,5,6,0);
                button.Padding=new Thickness(10,6,10,6);
                tools.Children.Add(button);
            }
            Inspect("查變數",()=>new[]{guide.Variable+"　"+guide.Value,c.Status(n).Evidence});
            Inspect("查位置與來源",()=>QuestLocations(c,n,plan,level));
            Inspect("攻略詳情",()=>guide.Details.Prepend(guide.Action).Append(guide.Completion));
            if (preparations.GetValueOrDefault(n) is {Have:long have} prep && have<prep.Need)
            {
                Inspect($"試看補足{prep.Item}後",()=>new[]{
                    $"僅試算　{prep.Item} {have} → {prep.Need} 件。補足 {prep.Need-have} 件後仍須交付，請先核對可用數量及任務簿。"});
                var trial=(Button)tools.Children[tools.Children.Count-1];
                trial.Foreground=Brushes.White;
                trial.Background=Ink(Teal);
            }
            panel.Children.Add(tools);
            panel.Children.Add(more);
            var card=Card(panel,14);
            AutomationProperties.SetName(card,"選取步驟 "+n.Id);
            selected.Content=card;
        }

        Button Branch(StoryNode parent,StoryNode target,string name,string title,string heading,Func<IEnumerable<string>> explain)
        {
            var caption=LabelText(title,13,Dark,true);
            caption.TextWrapping=TextWrapping.Wrap;
            caption.TextAlignment=TextAlignment.Center;
            var button=new Button {Content=caption,Width=155,Padding=new Thickness(8,9,8,9),
                Margin=new Thickness(0,3,0,3),BorderBrush=Ink("#BCD3DB")};
            AutomationProperties.SetName(button,name);
            void Show()
            {
                Select(parent);
                view.Branch=(heading,target);
                selectedBranch=button;
                button.BorderBrush=Ink(Teal);
                button.Background=Ink("#DDF5EF");
                var info=Stack(LabelText(heading+"　 /　 "+title,14,Teal,true));
                foreach (var text in explain()) info.Children.Add(Note(text,Dark));
                info.Children.Add(Note("僅查看關聯，遊戲進度保持不變。"));
                info.Children.Add(ActionButton("返回所屬步驟",()=>Select(parent),true));
                selected.Content=Card(info,14);
            }
            button.Click+=(_,_)=>Show();
            if (view.Selected==parent && view.Branch==(heading,target)) restoreBranch=Show;
            return button;
        }

        void Render(bool vertical)
        {
            view.List=vertical;
            foreach (var b in new[]{chart,list})
            {
                bool on=b==(vertical?list:chart);
                b.Background=Ink(on?Teal:"#FFFFFF");
                b.Foreground=Ink(on?"#FFFFFF":Dark);
                b.Padding=new Thickness(9,6,9,6);
                b.Margin=new Thickness(3,0,0,0);
            }
            nodes.Clear();
            restoreBranch=null;
            var track=new StackPanel {Orientation=vertical?Orientation.Vertical:Orientation.Horizontal,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,8,0,8)};
            int number=0;
            void Arrow()
            {
                var link=LabelText(vertical?"↓":"→",22,"#709AAF",false,new Thickness(1,0,1,0));
                link.HorizontalAlignment=HorizontalAlignment.Center;
                track.Children.Add(link);
            }
            void Hint(StoryNode step,string label,string text,Panel parent)
            {
                var button=ActionButton("",()=>Select(step));
                var caption=LabelText(label,12,Muted);
                var title=LabelText(text,13,Teal,true,new Thickness(0,4,0,0));
                title.TextWrapping=TextWrapping.Wrap;
                title.TextAlignment=TextAlignment.Center;
                caption.HorizontalAlignment=HorizontalAlignment.Center;
                button.Content=Stack(caption,title);
                button.Background=Ink("#F3F8FA");
                if (!vertical) button.Width=121;
                button.Padding=new Thickness(7,10,7,10);
                button.Margin=new Thickness(0,3,0,3);
                button.VerticalAlignment=VerticalAlignment.Center;
                AutomationProperties.SetName(button,label+" "+text);
                parent.Children.Add(button);
            }
            // 只有相連且同組的目標共用一欄。額外目標與主目標不能因同號混成同一路徑。
            for (int k=0;k<visible.Length;)
            {
                int start=k++;
                int? group=c.Objective(visible[start])?.Group;
                bool extra=task!.Extra.Contains(visible[start].Id);
                while (k<visible.Length && group>0 && c.Objective(visible[k])?.Group==group &&
                    task.Extra.Contains(visible[k].Id)==extra) k++;
                if (start!=0) Arrow();
                var first=visible[start];
                var related=Stack();
                foreach (var n in visible[start..k].Where(active.Contains))
                foreach (var side in c.QuestStep(root,n,level).Related.Distinct())
                {
                    if (c.Definition(side) is not {Type:2} branch) continue;
                    related.Children.Add(Branch(n,side,"關聯支線 "+branch.Name,branch.Name,"支線步驟",()=>
                        c.CurrentGoals(side).SelectMany(g=>
                        {
                            var detail=c.GuideStep(side,g,level);
                            return new[]{detail.Action,detail.Variable,detail.Value,detail.Requirement,detail.Completion};
                        })));
                }
                if (related.Children.Count>0)
                {
                    related.Children.Insert(0,LabelText("關聯支線",12,Teal,true));
                    related.VerticalAlignment=VerticalAlignment.Center;
                    track.Children.Add(related);
                    Arrow();
                }
                var prep=k-start==1?preparations.GetValueOrDefault(first):null;
                bool sea=prep is {Coordinates.Length:>0};
                if (sea)
                {
                    Hint(first,"核對線索",prep!.Clue,track);
                    Arrow();
                    Hint(first,"航行定位",prep.Coordinates,track);
                    Arrow();
                }
                else if (prep is {Stores.Length:>0})
                {
                    var options=Stack();
                    if (prep.Stores.Length>1)
                    {
                        var label=LabelText("擇一取得",12,Muted);
                        label.HorizontalAlignment=HorizontalAlignment.Center;
                        options.Children.Add(label);
                    }
                    foreach (string store in prep.Stores) Hint(first,"現貨待確認",store,options);
                    track.Children.Add(new Border {Background=Ink("#EFF4F6"),CornerRadius=new CornerRadius(8),
                        Padding=new Thickness(6),VerticalAlignment=VerticalAlignment.Center,Child=options});
                    Arrow();
                }
                var column=Stack();
                column.VerticalAlignment=VerticalAlignment.Center;
                if (k-start>1)
                {
                    var header=LabelText("同組目標",12,Muted,true);
                    header.HorizontalAlignment=HorizontalAlignment.Center;
                    column.Children.Add(header);
                    track.Children.Add(new Border {Background=Ink("#EEF4F6"),CornerRadius=new CornerRadius(8),
                        Padding=new Thickness(7),Child=column,VerticalAlignment=VerticalAlignment.Center});
                }
                else track.Children.Add(column);
                foreach (var n in visible[start..k])
                {
                    bool now=active.Contains(n),complete=done.Contains(n);
                    var guide=guides[n];
                    string state=now?"▶ 目前 ":complete?"✓ ":Unknown(n) || status.Done==true?"？ 待確認 ":"○ 後續 ";
                    var heading=LabelText(state+(++number)+(complete?" 已完成":"")+(extra?" · 額外":""),12,
                        now?"#934605":complete?Teal:Muted,true);
                    var action=LabelText(vertical || now && guide.Action.Length>0?
                        (guide.Action.Length>0?guide.Action:ObjectiveText(c,n)):guide.Title,13,now?"#8D470A":Dark,true,
                        new Thickness(0,4,0,0));
                    action.TextWrapping=TextWrapping.Wrap;
                    action.TextAlignment=vertical?TextAlignment.Left:TextAlignment.Center;
                    if (!vertical)
                    {
                        action.MaxHeight=56;
                        heading.HorizontalAlignment=HorizontalAlignment.Center;
                    }
                    var button=ActionButton("",()=>Select(n),true);
                    button.Content=Stack(heading,action);
                    button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    button.Padding=new Thickness(8,9,8,9);
                    button.MinHeight=66;
                    button.ToolTip=guide.Action.Length>0?guide.Action:ObjectiveText(c,n);
                    AutomationProperties.SetName(button,"查看節點 "+n.Id);
                    AutomationProperties.SetAutomationId(button,$"QuestNode-{root}-{n}");
                    var slot=new Grid();
                    if (!complete && !now && !vertical)
                        slot.Children.Add(new Rectangle {Stroke=Ink("#7498AB"),StrokeDashArray=new DoubleCollection{3,3},
                            RadiusX=7,RadiusY=7});
                    slot.Children.Add(button);
                    var tile=new Border {Child=slot,CornerRadius=new CornerRadius(9),Margin=new Thickness(0,3,0,3),
                        Background=Ink(now?"#FFF3DB":complete?"#E1F4EF":"#FFFFFF")};
                    if (!vertical) tile.Width=now?154:122;
                    AutomationProperties.SetName(tile,(now?"目前步驟 ":complete?"完成步驟 ":"預覽步驟 ")+n.Id+" "+guide.Title);
                    nodes.Add(n,tile);
                    column.Children.Add(tile);
                }
                if (sea || prep is {Need:>0})
                {
                    Arrow();
                    Hint(first,sea?"取得後":"交付後","核對任務簿",track);
                }
                foreach (var n in visible[start..k])
                foreach (var choices in guides[n].Options.GroupBy(opt=>opt.Dialog))
                {
                    Arrow();
                    var name=LabelText("對話分支",12,Muted,true);
                    name.HorizontalAlignment=HorizontalAlignment.Center;
                    var fork=Stack(name);
                    foreach (var option in choices)
                        fork.Children.Add(Branch(n,option.Key,"對話選項 "+option.Key.Id,option.Caption,"選取分支",
                            ()=>option.Outcomes.DefaultIfEmpty("選項結果未核對。").Prepend($"{option.Dialog}　·　{option.Key}")));
                    track.Children.Add(new Border {Child=fork,Background=Ink("#EFF5F7"),CornerRadius=new CornerRadius(8),
                        Padding=new Thickness(8),VerticalAlignment=VerticalAlignment.Center});
                }
                // 同一對話可接多項任務，不推定互斥。任務事件的引用沒有目標鍵，另列於末尾。
                var handoffs=visible[start..k].SelectMany(n=>links[n])
                    .Concat(k==visible.Length?links[null]:[]).GroupBy(e=>e.To).ToArray();
                if (handoffs.Length>0)
                {
                    Arrow();
                    var caption=LabelText("關聯任務",12,Muted,true);
                    caption.HorizontalAlignment=HorizontalAlignment.Center;
                    var next=Stack(caption);
                    foreach (var edges in handoffs)
                    {
                        var other=edges.Key;
                        var definition=c.Definition(other);
                        var anchor=edges.First().OriginStep??first;
                        next.Children.Add(Branch(anchor,other,"接任務關聯 "+other.Id,definition?.Name??c.Caption(other),
                            "關聯依據",()=>new[]{$"{other}　·　{c.Status(other).Progress}",definition?.Detail??"",
                                "這些事件或對話可能接到此任務，請以遊戲任務簿確認。"}
                                .Concat(edges.Select(e=>e.Evidence).Distinct())));
                    }
                    track.Children.Add(new Border {Child=next,Background=Ink("#EFF5F7"),CornerRadius=new CornerRadius(8),
                        Padding=new Thickness(8),VerticalAlignment=VerticalAlignment.Center});
                }
            }
            // 只還原本次資料與劇透層仍能顯示的出口，重新取當局判讀。
            if (restoreBranch!=null) restoreBranch();
            else Select(view.Selected,view.Manual);
            if (vertical)
            {
                AutomationProperties.SetName(track,"任務步驟清單");
                diagram.Content=track;
                return;
            }
            var scroll=new ScrollViewer {Content=track,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=QuestDots(),
                Margin=new Thickness(0,8,0,0),MinHeight=156};
            AutomationProperties.SetName(scroll,"任務節點圖");
            scroll.Loaded+=(_,_)=>
            {
                FrameworkElement? tile=selectedBranch ?? (FrameworkElement?)nodes.GetValueOrDefault(view.Selected);
                if (tile==null || !track.IsAncestorOf(tile)) return;
                double x=tile.TranslatePoint(new Point(),track).X;
                scroll.ScrollToHorizontalOffset(x-(scroll.ViewportWidth-tile.ActualWidth)/2);
            };
            diagram.Content=scroll;
        }
    }

    private static IEnumerable<string> QuestLocations(WorldCatalog c,StoryNode node,QuestAction plan,int level)
    {
        yield return plan.Position;
        if (level!=2) yield break;
        var db=DiscoveryCatalog.Current.Atlas;
        foreach (var key in c.Graph.Facts(node).Where(e=>!e.Candidate).Select(e=>e.To.Atlas).OfType<AtlasKey>().Distinct())
        {
            if (!db.Entries.TryGetValue(key,out var entry)) continue;
            yield return entry.Title;
            foreach (var source in Routes(db,entry)) yield return SourceText(source,c,true);
        }
    }
}
