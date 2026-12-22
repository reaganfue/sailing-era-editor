using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace SailingEra;

public partial class BridgeWindow
{
    private enum QuestLayer { All,Summary,Steps }

    private sealed record QuestChoice(WorldItem Item,string Category,string Title,string Hint);

    private FrameworkElement QuestWorkspace(WorldCatalog c,FrameworkElement page,ComboBox results,
        Func<WorldItem,StoryNode> rootOf,TaskMenu? menu,int? tracked,Action<WorldItem> choose)
    {
        var entries=results.Items.Cast<WorldItem>().Select(i=>
        {
            var root=rootOf(i);
            var task=c.Definition(root);
            var status=i.Task?.Status??c.Status(root);
            return new QuestChoice(i,(task?.Category??"未分類")+"　·　"+status.Progress,
                i.Task?.Route!=null?i.Title:QuestName(c,root,i),
                root.Id==tracked?"正在追蹤":task?.Person?.Name??(task?.Chapter is {Length:>0} chapter?chapter:status.Trigger));
        }).ToArray();
        var list=new ListBox {ItemsSource=entries,ItemContainerStyle=(Style)FindResource("QuestChoice"),
            BorderThickness=new Thickness(0),MaxHeight=456,Margin=new Thickness(0,8,0,0),
            SelectedIndex=results.SelectedIndex,IsSynchronizedWithCurrentItem=false};
        AutomationProperties.SetName(list,"任務側欄");
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        if (list.SelectedItem!=null) list.ScrollIntoView(list.SelectedItem);
        list.SelectionChanged+=(_,_)=>{ if (list.SelectedItem is QuestChoice row) choose(row.Item); };
        var rail=Stack(LabelText($"任務與事件 · {entries.Length}",15,Dark,true,new Thickness(3,3,0,10)));
        if (menu!=null) rail.Children.Add(menu.SidebarFilters());
        rail.Children.Add(list);
        var box=Card(rail,9);
        box.VerticalAlignment=VerticalAlignment.Top;
        var grid=Split(box,page,25,12);
        grid.RowDefinitions.Add(new() {Height=GridLength.Auto});
        grid.RowDefinitions.Add(new() {Height=GridLength.Auto});
        grid.SizeChanged+=(_,eventArgs)=>
        {
            if (!eventArgs.WidthChanged) return;
            bool compact=eventArgs.NewSize.Width<790;
            var first=grid.ColumnDefinitions[0];
            first.Width=compact?new GridLength(0):new GridLength(232);
            Grid.SetColumn(box,compact?1:0);
            Grid.SetRow(page,compact?1:0);
            page.Margin=compact?new Thickness(0,10,0,0):new Thickness(12,0,0,0);
            list.MaxHeight=compact?82:456;
        };
        return grid;
    }

    private static bool QuestPage(int group)=>group is TaskQuery or ActiveTasks or DoneTasks;

    // 可見的線索地標供搜尋。尋寶海域不能當作任務的接取港。
    private static string QuestLandmarks(WorldCatalog c,StoryTask? task,int level)
    {
        if (task==null || task.Dynamic) return "";
        var root=StoryNode.Task(task);
        var steps=level==2?task.GoalIds.Select(id=>StoryNode.Goal(false,id)):c.CurrentGoals(root);
        return string.Join(" ",steps.Where(n=>c.Objective(n)?.TraceType is 4 or 5)
            .Select(n=>c.QuestLandmark(root,n,level))
            .Concat(WorldCatalog.ArchiveFor(task,level).Select(g=>g.Detail)));
    }

    private void ScrollToQuest(FrameworkElement view)
    {
        // 換層時先完成排版，避免把已經撤下的列表高度當成新頁的捲動範圍。
        Viewport.UpdateLayout();
        var top=view.TranslatePoint(new Point(),Viewport).Y;
        if (QuestChildren(view).OfType<Border>().FirstOrDefault(b=>AutomationProperties.GetName(b)
            .StartsWith("目前步驟 ",StringComparison.Ordinal)) is { } now)
        {
            double y=now.TranslatePoint(new Point(),Viewport).Y;
            if (y-top+now.ActualHeight+20>Viewport.ViewportHeight) top=y;
        }
        Viewport.ScrollToVerticalOffset(Viewport.VerticalOffset+top-12);
    }

    private static IEnumerable<FrameworkElement> QuestChildren(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            yield return child;
            foreach (var e in QuestChildren(child)) yield return e;
        }
    }

    // 同局更新重建內容時，只把原來在任務卡內的焦點交還給同一控制項。
    private Action? PreserveQuestFocus(FrameworkElement view)
    {
        if (FocusManager.GetFocusedElement(this) is not FrameworkElement prior) return null;
        if (prior.TemplatedParent is Expander toggle) prior=toggle;
        string key=AutomationProperties.GetAutomationId(prior);
        if (key=="" || !QuestChildren(view).Contains(prior)) return null;
        bool keyboard=prior.IsKeyboardFocusWithin;
        return ()=>
        {
            if (QuestChildren(view).FirstOrDefault(e=>AutomationProperties.GetAutomationId(e)==key) is not { } target)
                return;
            FocusManager.SetFocusedElement(this,target);
            if (keyboard && IsActive) target.Focus();
        };
    }

    private static string ObjectiveText(WorldCatalog c,StoryNode node)
    {
        if (c.Objective(node) is not { } g) return "目標內容待確認";
        var text=string.IsNullOrWhiteSpace(g.Detail)?g.Name:g.Detail;
        if (node.Kind=="委託目標")
            text=text.Replace("item%",DiscoveryCatalog.Current.Atlas.Entries.GetValueOrDefault(
                new(AtlasKind.Item,g.Param1))?.Name??"指定貨物").Replace("amount%",g.Param2.ToString());
        return string.IsNullOrWhiteSpace(text)?"目標內容待確認":text;
    }

    private static string QuestName(WorldCatalog c,StoryNode root,WorldItem? item)
    {
        string? name=c.Definition(root)?.Name??item?.Task?.Definition?.Name??
            c.Journal.FirstOrDefault(e=>e.Id==root.Id && e.TaskData!=null)?.Name;
        return !string.IsNullOrWhiteSpace(name)?name:item?.Title??c.Caption(root);
    }

    private static string QuestActionsSummary(QuestExit[] exits)
    {
        var actions=exits.OrderByDescending(e=>e.Step!=null && !e.Return).ThenByDescending(e=>e.Target.IsTask)
            .Select(e=>e.Action).Distinct().ToArray();
        return string.Join(" ／ ",actions.Take(2))+(actions.Length>2?$"　另有 {actions.Length-2} 項，詳見流程圖。":"");
    }

    private static string QuestHint(WorldCatalog c,StoryNode root,int level)
    {
        var current=c.CurrentGoals(root).ToArray();
        if (current.Length>0) return string.Join("　／　",current.Select(n=>ObjectiveText(c,n)));
        if (c.Status(root).Done==true || c.Proofs.GetValueOrDefault(new("當局完成",root.Id)) is {Done:true,Conflict:false})
        {
            var next=c.NextQuests(root,level);
            if (next.Length>0)
            {
                string prefix=c.Frame!=null?"完成名單只有編號。以下為同號候選。":"已完成。";
                return prefix+QuestActionsSummary(next);
            }
            if (c.QuestEnding(root,level) is {Length:>0} ending) return ending;
            return level==2?"任務已完成，後續未確認。可回顧已記錄的步驟。":"任務已完成，可回顧已記錄的步驟。切到完整流程查後續。";
        }
        if (level==2 && c.Definition(root) is {Detail.Length:>0} def) return def.Detail;
        return "目前步驟尚未讀到，請在遊戲中確認是否已接取這項任務。";
    }

    private static Grid QuestSelector(ComboBox box,TextBlock placeholder)
    {
        var grid=new Grid();
        grid.Children.Add(box);
        placeholder.IsHitTestVisible=false;
        placeholder.VerticalAlignment=VerticalAlignment.Center;
        placeholder.Margin=new Thickness(14,0,38,0);
        placeholder.TextWrapping=TextWrapping.NoWrap;
        placeholder.TextTrimming=TextTrimming.CharacterEllipsis;
        grid.Children.Add(placeholder);
        return grid;
    }

    private static void QuestPlaceholder(TextBlock label,ComboBox box,int? tracked)
    {
        label.Visibility=box.SelectedItem==null && box.Items.Count>0?Visibility.Visible:Visibility.Collapsed;
        if (label.Visibility==Visibility.Collapsed) {label.Text="";return;}
        var entries=box.Items.Cast<WorldItem>().Where(i=>i.Key.Id==tracked && i.Task?.Route==null).Take(2).ToArray();
        label.Text=entries is [var task]?$"{task.Task?.Definition?.Name??task.Title}　追蹤中 · 顯示全部 {box.Items.Count} 筆":
            $"全部任務　·　共 {box.Items.Count} 筆";
    }

    // 列表與遊戲追蹤分開。追蹤標記只改排序，不縮小結果集合。
    private static FrameworkElement QuestList(WorldCatalog c,IEnumerable<WorldItem> found,
        Func<WorldItem,StoryNode> rootOf,int level,int? tracked,Action<WorldItem> choose)
    {
        var rows=found.OrderByDescending(i=>rootOf(i).Id==tracked).ToArray();
        var body=Stack();
        int active=0,done=0,unknown=0,unclassified=0;
        int actionable=0,partial=0,pending=0,unread=0;
        foreach (var item in rows)
        {
            var root=rootOf(item);
            var status=item.Task?.Status??c.Status(root);
            bool marked=root.Id==tracked;
            if (status.Progress=="已完成") done++;
            else if (status.Progress=="進行中") active++;
            else unknown++;
            var t=c.Definition(root);
            if (t==null || t.Matches("未分類")) unclassified++;
            string? next=null;
            if (item.Task?.Route==null && status.Done!=true)
            {
                var goals=c.CurrentGoals(root).ToArray();
                var mission=c.Frame?.Doing?.FirstOrDefault(m=>m.Id==root.Id);
                if (status.Active!=true || mission is {Objectives:null}) unread++;
                else if (mission is {Extra:null}) partial++;
                else if (goals.Length==0) pending++;
                else
                {
                    var actions=goals.Select(g=>c.QuestStep(root,g,level)).ToArray();
                    if (t is {Dynamic:false})
                        next=string.Join("　／　",actions.Select(a=>a.Action).Where(s=>s!=""));
                    if (actions.All(a=>a.Action.Length==0)) pending++;
                    else if (actions.Any(a=>a.Action.Length==0 || a.Detail.Contains("待確認") ||
                        a.Position=="" && a.Detail=="")) partial++;
                    else actionable++;
                }
            }
            string title=item.Task?.Route!=null?item.Title:QuestName(c,root,item);
            var heading=LabelText(title,16,Dark,true);
            var sub=Note(item.Task?.Route!=null?status.Summary:
                string.IsNullOrEmpty(next)?QuestHint(c,root,level):next,Dark);
            sub.TextTrimming=TextTrimming.CharacterEllipsis;
            sub.MaxHeight=43;
            string category=t?.Category??"未分類";
            string group=c.Journal.FirstOrDefault(e=>e.Id==root.Id && e.TaskData!=null)?.TaskData is { } data?
                $"　·　目標組 {data.Group}":"";
            var person=t?.Person==null?"":"　·　"+t.Person.Name;
            string crew=item.Task?.RecruitmentSummary()??"";
            if (crew!="") person+="　·　"+crew;
            var info=LabelText($"{category}{person}　·　{status.Progress}{group}　·　#{root.Id}",12,Muted);
            var go=ActionButton("查看進度與流程",()=>choose(item),true);
            AutomationProperties.SetAutomationId(go,$"QuestOpen-{item.Key}");
            AutomationProperties.SetName(go,"開啟 "+title+" "+root.Id);
            var panel=Stack(Split(heading,Badge(marked?"追蹤中":status.Trigger,marked?Teal:Muted,marked?"#DBF3EE":"#F1F5F6")),
                sub,Split(info,go));
            var tile=Card(panel,12);
            tile.Margin=new Thickness(0,7,0,0);
            body.Children.Add(tile);
        }
        if (rows.Length==0) return Card(Note("沒有符合的紀錄，請更換搜尋條件。"));
        if (level==2 && rows[0].Task?.Route==null)
        {
            void Coverage(string name,QuestGuideCoverage data)
            {
                string note=data.Available?
                    $"{name}　{data.QuestRows} 筆任務 · {data.ObjectiveRows} 筆目標 · 已配對 {data.MatchedObjectiveRows}"+
                    $" · 可判讀 {data.ValidObjectiveRows} · 部分可判讀 {data.PartialObjectiveRows} · 未配對 {data.UnmatchedObjectiveRows}":
                    $"{name}　定義未讀到";
                if (data.Available && data.PartialObjectiveRows>0)
                    note+=$"\n部分條件已逐項說明 {data.ReviewedPartialObjectiveRows}/{data.PartialObjectiveRows} 筆"+
                        $"（{data.PartialConditionGroups} 組、{data.PartialConditionRows} 項）。"+
                        data.PlaytestSummary;
                var line=Note(note);
                line.ToolTip=string.Join("\n",data.Details);
                body.Children.Insert(0,line);
            }
            if (c.Frame==null) Coverage("本槽委託",c.LocalQuestGuideCoverage);
            Coverage("同版攻略總表",c.QuestGuideCoverage);
        }
        if (rows[0].Task?.Route==null)
            body.Children.Insert(0,Note($"當前指引　有行動 {actionable}　·　部分 {partial}　·　待查 {pending}　·　未讀到進度 {unread}"));
        body.Children.Insert(0,Note($"任務列表　·　進行中 {active}　·　已完成 {done}　·　其他狀態 {unknown}　·　未分類 {unclassified}",Teal));
        return body;
    }

    private static FrameworkElement QuestIntro(WorldCatalog c,StoryNode root,WorldItem? item,int level,Action open,Action back)
    {
        var t=c.Definition(root);
        var hint=QuestHint(c,root,c.Status(root).Done==true?level:0);
        var body=Stack(Split(LabelText(QuestName(c,root,item),19,Dark,true),Badge(c.Status(root).Progress)),
            Note(string.Join("　·　",new[]{t?.Category,t?.Chapter,t?.Person?.Name,"#"+root.Id}.Where(s=>!string.IsNullOrEmpty(s)).Distinct())),
            Line(LabelText("任務說明",14,Teal,true)));
        if (!string.IsNullOrWhiteSpace(t?.Detail) && (level==2 || c.Proofs.ContainsKey(root)) && t.Detail!=hint)
            body.Children.Add(Note(t.Detail,Dark));
        body.Children.Add(Line(Note((c.CurrentGoals(root).Any()?"目前步驟　":"")+hint,Dark)));
        body.Children.Add(Split(ActionButton("返回任務列表",back,true),Primary("查看進度與流程",open)));
        foreach(string row in c.ArchiveNotes(t,level)) body.Children.Add(Line(Note(row,Dark)));
        return Card(body);
    }
}
