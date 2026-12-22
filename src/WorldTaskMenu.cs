using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace SailingEra;

public partial class BridgeWindow
{
    private const int TaskQuery=18,StoryEvents=19;
    private sealed record TaskChoice(StoryTask? Definition,WorldPorts.Place[] Ports,bool Guild,
        StoryStatus Status,StoryEdge[]? Route=null)
    {
        // 完整流程可查全部目標。提示與詳細條件提供本次可用的目標集合。
        internal IReadOnlySet<int>? VisibleGoalIds { get; init; }
        internal WorldCatalog? Source { get; init; }

        internal IEnumerable<RecruitmentTask> CrewLinks(string tag)
        {
            if (Definition==null) yield break;
            foreach (var link in Recruitment.ForTask(Definition))
            {
                if (Route!=null && link.Goal!=0 && !Route.Any(e=>e.To.IsGoal && e.To.Id==link.Goal)) continue;
                if (VisibleGoalIds!=null && link.Goal!=0 && !VisibleGoalIds.Contains(link.Goal) &&
                    !(Route==null && Status.Done==true && link.IsJoining)) continue;
                if (tag=="夥伴入隊" && (!link.IsJoining ||
                    link.Hero>0 && Source is {StoryHero:>0} c && link.Hero!=c.StoryHero)) continue;
                if (tag=="夥伴個人任務" && link.Kind!=RecruitmentKind.Personal) continue;
                if (tag=="離隊與重逢" && link.Kind is not (RecruitmentKind.Departure or RecruitmentKind.Reunion)) continue;
                yield return link;
            }
        }

        internal IEnumerable<int> Companions(string tag)
        {
            var roles=CrewLinks(tag).Select(x=>x.Role);
            if (tag=="夥伴任務" && Definition?.Person is {Companion:true} p) roles=roles.Append(p.Id);
            return roles.Distinct();
        }

        internal string RecruitmentSummary()
        {
            return string.Join(" ／ ",CrewLinks("夥伴任務").GroupBy(x=>x.Role).Select(group=>
            {
                var state=Recruitment.State(Source,group.Key);
                string label=string.Join("、",group.Select(x=>x.Label).Distinct());
                return $"{label} · {state.Label}（{state.Roster}）";
            }));
        }

        private (WorldPerson Person,WorldPorts.Place Port)? RelatedTavern
        {
            get
            {
                if (Definition is not {Type:2,Role:0,Chapter.Length:>0,Dynamic:false} task || Ports.Length==0)
                    return null;
                var db=DiscoveryCatalog.Current;
                if (!db.Stories.Tasks.TryGetValue(task.Id,out var known) || task.Chapter!=known.Chapter ||
                    !task.Objectives.SequenceEqual(known.Objectives) || !task.Extra.SequenceEqual(known.Extra))
                    return null;
                // 章名只用於核對角色。角色 ID 由目標的結束對話及該港的酒館話題取得。
                var owners=Route==null?task.GoalIds:Route.Where(e=>!e.Candidate && e.To.IsGoal).Select(e=>e.To.Id);
                var pairs=from id in owners
                          where task.GoalIds.Contains(id) && (VisibleGoalIds==null || VisibleGoalIds.Contains(id))
                          let goal=db.Stories.Goals.GetValueOrDefault(id)
                          where goal is {Port:>0}
                          from port in Ports
                          where port.Id==goal.Port && port.Facilities.Contains(2)
                          from key in goal.Conditions
                          let rule=db.Stories.Conditions.GetValueOrDefault(key)
                          where rule is {Aligned:true,Types:[4],Param:[>0 and <=int.MaxValue],Amount:[1],Param2:[0]}
                          from meeting in db.Locations.Meetings.GetValueOrDefault((int)rule.Param[0])??[]
                          where meeting.Port==port.Id && meeting.Phase.Contains("結束",StringComparison.Ordinal)
                          let person=db.Locations.People.GetValueOrDefault(meeting.Role)
                          where person is {Type:2} && person.Name==task.Chapter && person.Ports.Contains(port.Id)
                          select (Person:person,Port:port);
                return pairs.DistinctBy(p=>(p.Person.Id,p.Port.Id)).Take(2).ToArray() is [var match]?match:null;
            }
        }
        internal WorldPerson? RelatedPerson=>Definition?.Person??RelatedTavern?.Person;
        internal string PersonLabel=>Definition is {Role:>0}?Definition.RoleLabel:
            RelatedTavern is { } match?$"{match.Person.Title} #{match.Person.Id} · {match.Person.Kind} · {match.Port.Name}":"";
        internal string SearchNames=>string.Join(" ",Ports.Select(p=>p.Name).Distinct().Prepend(PersonLabel));
        internal bool Matches(string tag)=>Definition==null?(tag=="全部" || tag==(Guild?"委託":"未分類")):
            Definition.Matches(tag) || tag=="人物任務" && (Definition.Role==0 && RelatedPerson!=null ||
                Definition.Person?.Companion==true || CrewLinks(tag).Any()) ||
            CrewFilter(tag) && Companions(tag).Any();
    }

    private static bool CrewFilter(string tag)=>tag is "夥伴任務" or "夥伴入隊" or "夥伴個人任務" or "離隊與重逢";
    private static readonly string[] JoinStates=["全部","已入隊","未入隊","已離隊","未確認"];
    private static readonly string[] RosterStates=["全部","同行","持有，未同行","名冊未列入","名冊未核對"];

    private static bool MatchCrew(WorldCatalog? source,int role,ComboBox membership,ComboBox roster)
    {
        if (membership.SelectedIndex<=0 && roster.SelectedIndex<=0) return true;
        var state=Recruitment.State(source,role);
        return (membership.SelectedIndex<=0 || state.Label==membership.SelectedItem as string) &&
            (roster.SelectedIndex<=0 || state.Roster==roster.SelectedItem as string);
    }

    private static void MissingHistory(StackPanel panel,ComboBox membership,ComboBox roster)
    {
        if (membership.SelectedItem is not ("未入隊" or "已離隊")) return;
        panel.Children.Add(Note("本局首次加入與離隊歷史未核對，無法據此區分未入隊與已離隊。可改查名冊未列入的夥伴。","#934605"));
        panel.Children.Add(ActionButton("查名冊未列入",()=>
        {
            membership.SelectedIndex=0;
            roster.SelectedItem="名冊未列入";
        }));
    }

    // 只對本次來源和劇透層級可見的候選產生選單。寬窄版共用同一個選取。
    private sealed class TaskMenu
    {
        private readonly List<WorldItem> items;
        private readonly List<WorldItem> branches;
        internal event Action? Changed;
        private readonly Grid wide=new();
        private readonly ComboBox category,more;
        private readonly StackPanel fields=new();
        private readonly List<Button> buttons=new();
        private bool busy;
        private string Tag=>category.SelectedItem as string??"全部";
        private string first="",second="";
        private string fieldsTag="";
        private ComboBox? primary,secondary;
        private Dictionary<string,string>? regionNames;
        private readonly string[] direct=["全部","主線","支線","人物任務","夥伴任務","夥伴入隊"];
        private readonly ComboBox membership=Menu("入隊狀態",JoinStates);
        private readonly ComboBox roster=Menu("名冊狀態",RosterStates);
        internal void ExplainHistory(StackPanel panel)
        {
            if (CrewFilter(Tag)) MissingHistory(panel,membership,roster);
        }
        internal StackPanel Panel { get; }
        private readonly ComboBox target=Menu("查詢對象",new[]{"查任務","查分支"});
        private readonly ComboBox trigger=Menu("觸發",new[]{"全部","已觸發","未觸發","未核對"});
        private readonly ComboBox progress=Menu("進度",Array.Empty<string>());
        private readonly ComboBox need=Menu("前置",new[]{"全部","已知前置符合","尚缺","未核對","不適用"});
        private readonly TextBlock heading=Note("進度");
        internal bool Branch=>target.SelectedIndex==1;
        internal string Summary=>string.Join(" · ",new[]{target.SelectedItem,category.SelectedItem,first,second,
            trigger.SelectedItem,progress.SelectedItem,need.SelectedItem,membership.SelectedItem,roster.SelectedItem}
            .Where(v=>v is string s && s!="" && s!="全部"));
        internal event Action? Cleared;
        internal void ShowTriggered()=>trigger.SelectedItem="已觸發";
        internal Grid SidebarFilters()
        {
            ComboBox Copy(ComboBox source,string label)
            {
                var box=Menu("側欄"+label,source.Items.Cast<string>().Skip(1).Prepend("全部"+label).ToArray());
                box.Height=33;
                box.FontSize=12;
                box.SelectedIndex=source.SelectedIndex;
                box.SelectionChanged+=(_,_)=>source.SelectedIndex=box.SelectedIndex;
                return box;
            }
            return Split(Copy(category,"類別"),Copy(progress,Branch?"路徑":"進度"),50,4);
        }
        internal void View(bool branch)
        {
            busy=true;
            target.SelectedIndex=branch?1:0;
            trigger.SelectedIndex=need.SelectedIndex=0;
            progress.ItemsSource=branch?new[]{"全部","已走","可選","尚不可選","已排除","未核對"}:
                new[]{"全部","進行中","已完成","失敗","過期","尚未開始","未核對"};
            heading.Text=branch?"路徑狀態":"進度";
            AutomationProperties.SetName(progress,heading.Text);
            progress.SelectedIndex=0;
            busy=false;
        }

        internal TaskMenu(List<WorldItem> tasks):this(tasks,tasks) { }

        internal TaskMenu(List<WorldItem> tasks,List<WorldItem> paths)
        {
            items=tasks;
            branches=paths;
            string[] others=["夥伴個人任務","離隊與重逢","委託","懸賞","未分類"];
            membership.SelectedIndex=roster.SelectedIndex=0;
            foreach (var filter in new[]{membership,roster})
                filter.SelectionChanged+=(_,_)=>{if (!busy) {RefreshOptions();Changed?.Invoke();}};
            category=Menu("任務類別",direct.Concat(others));
            category.SelectedIndex=0;
            more=Menu("更多任務類別",others.Prepend("更多"));
            more.SelectedIndex=0;
            foreach (string tag in direct)
            {
                var b=ActionButton(tag,()=>category.SelectedItem=tag);
                AutomationProperties.SetName(b,tag);
                b.Padding=new Thickness(3,6,3,6);
                buttons.Add(b);
                Put(b);
            }
            Put(more);
            void Put(FrameworkElement e)
            {
                wide.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(e,wide.Children.Count);
                e.Margin=new Thickness(0,0,5,0);
                wide.Children.Add(e);
            }
            var narrow=Split(Note("任務類別"),category,20);
            var filters=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Margin=new Thickness(0,6,0,0)};
            foreach (var field in new[]{Stack(Note("查詢對象"),target),Stack(Note("觸發"),trigger),Stack(heading,progress),
                         Stack(Note("前置"),need)})
            {
                field.Margin=new Thickness(0,0,5,0);
                filters.Children.Add(field);
            }
            var clear=ActionButton("清除篩選",()=>{Reset(Branch);Cleared?.Invoke();});
            filters.Visibility=Visibility.Collapsed;
            var expand=new Button {Content="篩選",Padding=new Thickness(9,6,9,6)};
            expand.Click+=(_,_)=>
            {
                bool show=filters.Visibility!=Visibility.Visible;
                filters.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                expand.Content=show?"收合篩選":"篩選";
            };
            clear.Padding=new Thickness(8,6,8,6);
            clear.Margin=new Thickness(5,0,0,0);
            var buttonsRow=Stack(expand,clear);
            buttonsRow.Orientation=Orientation.Horizontal;
            Panel=Stack(Split(Stack(wide,narrow),buttonsRow,0,5),fields,filters);
            View(false);
            target.SelectionChanged+=(_,_)=>{ if (!busy) {View(Branch);RefreshOptions();Changed?.Invoke();} };
            foreach (var box in new[]{trigger,progress,need})
                box.SelectionChanged+=(_,_)=>{if (!busy) Changed?.Invoke();};
            Panel.SizeChanged+=(_,e)=>
            {
                bool small=e.NewSize.Width<800;
                wide.Visibility=small?Visibility.Collapsed:Visibility.Visible;
                narrow.Visibility=small?Visibility.Visible:Visibility.Collapsed;
            };
            category.SelectionChanged+=(_,_)=>{ if (!busy) { ResetFields(); Changed?.Invoke(); } };
            more.SelectionChanged+=(_,_)=>
            {
                if (!busy && more.SelectedIndex>0) category.SelectedItem=more.SelectedItem;
                else if (!busy) category.SelectedIndex=0;
            };
        }

        internal void Reset(bool branch=false)
        {
            busy=true;
            category.SelectedIndex=0;
            busy=false;
            View(branch);
            ResetFields();
        }

        private static string Region(WorldPorts.Place place)=>$"港區 #{place.Region}";
        private static string Port(WorldPorts.Place place)=>$"{place.Name} #{place.Id}";
        private bool AcceptRegion(WorldPorts.Place place)=>first=="" || Region(place)==first;
        private IEnumerable<string> CompanionNames(TaskChoice t,bool keepSelected=false)
        {
            foreach (int role in t.Companions(Tag))
            {
                var p=DiscoveryCatalog.Current.Locations.People.GetValueOrDefault(role);
                string name=p==null?$"夥伴 #{role}":$"{p.Title} #{role} · {p.Kind}";
                if (keepSelected && name==first || MatchCrew(t.Source,role,membership,roster)) yield return name;
            }
        }
        internal bool Accept(WorldItem item)
        {
            if (item.Task is not { } t || (t.Route!=null)!=Branch || !t.Matches(Tag)) return false;
            if (!t.Status.Matches((string)trigger.SelectedItem,(string)progress.SelectedItem,(string)need.SelectedItem)) return false;
            if (CrewFilter(Tag)) return CompanionNames(t).Any(name=>first=="" || name==first);
            if (Tag=="支線") return first=="" && second=="" ||
                t.Ports.Any(p=>AcceptRegion(p) && (second=="" || Port(p)==second));
            return (first=="" || t.PersonLabel==first) && (second=="" || t.Definition?.Chapter==second);
        }

        private void ResetFields()
        {
            busy=true;
            first=second="";
            if (!CrewFilter(Tag)) membership.SelectedIndex=roster.SelectedIndex=0;
            more.SelectedIndex=direct.Contains(Tag)?0:more.Items.IndexOf(Tag);
            foreach (var b in buttons)
            {
                bool on=Equals(b.Content,Tag);
                b.Background=Ink(on?Teal:"#EFF5F6");
                b.Foreground=Ink(on?"#FFFFFF":Dark);
            }
            UpdateFields();
            busy=false;
        }

        internal void RefreshOptions()
        {
            busy=true;
            UpdateFields();
            busy=false;
        }

        private void UpdateFields()
        {
            bool side=Tag=="支線";
            string label=CrewFilter(Tag)?"夥伴":Tag switch { "主線"=>"主角路線","支線"=>"港區","人物任務"=>"人物",_=>"" };
            if (fieldsTag!=Tag)
            {
                fieldsTag=Tag;
                fields.Children.Clear();
                primary=secondary=null;
                regionNames=null;
                if (label=="") return;
                primary=Menu(label,Array.Empty<string>());
                if (Tag is "主線" or "支線")
                    secondary=Menu(side?"港口":"章節",Array.Empty<string>());
                var left=Stack(Note(label),primary);
                if (CrewFilter(Tag))
                {
                    if (membership.Parent is StackPanel previousState) previousState.Children.Remove(membership);
                    if (roster.Parent is StackPanel previousList) previousList.Children.Remove(roster);
                    var row=new System.Windows.Controls.Primitives.UniformGrid {Columns=3};
                    row.Children.Add(left);
                    row.Children.Add(Stack(Note("入隊狀態"),membership));
                    row.Children.Add(Stack(Note("名冊狀態"),roster));
                    fields.Children.Add(row);
                    fields.Children.Add(Note("名冊未列入不代表從未入隊。找不到人時，選「未確認」或「名冊未列入」查線索。"));
                }
                else fields.Children.Add(secondary==null?left:Split(left,Stack(Note(side?"港口":"章節"),secondary),50));
                primary.SelectionChanged+=(_,_)=>
                {
                    if (busy || primary==null) return;
                    first=Selected(primary);
                    RefreshOptions();
                    Changed?.Invoke();
                };
                if (secondary!=null)
                    secondary.SelectionChanged+=(_,_)=>
                    {
                        if (busy || secondary==null) return;
                        second=Selected(secondary);
                        Changed?.Invoke();
                    };
            }
            if (primary==null) return;
            var available=(Branch?branches:items).Select(i=>i.Task).OfType<TaskChoice>()
                .Where(t=>(t.Route!=null)==Branch && t.Matches(Tag)).ToArray();
            var places=side?available.SelectMany(t=>t.Ports).DistinctBy(p=>p.Id).ToArray():[];
            if (side) DisplayRegions(primary,places);
            first=SetOptions(primary,side?places.Select(Region):CrewFilter(Tag)?
                available.SelectMany(t=>CompanionNames(t,keepSelected:true)):available.Select(t=>t.PersonLabel),first);
            if (secondary!=null)
                second=SetOptions(secondary,side?places.Where(AcceptRegion).Select(Port):
                    available.Where(t=>first=="" || t.PersonLabel==first).Select(t=>t.Definition?.Chapter??""),second);
        }

        private static string Selected(ComboBox box)=>box.SelectedIndex>0?(string)box.SelectedItem:"";

        private static string SetOptions(ComboBox box,IEnumerable<string> values,string selection)
        {
            var options=values.Where(v=>v!="").Distinct().Order().Prepend("全部").ToArray();
            if (!options.SequenceEqual(box.Items.Cast<string>())) box.ItemsSource=options;
            box.SelectedItem=options.Contains(selection)?selection:"全部";
            box.IsEnabled=options.Length>1;
            return Selected(box);
        }

        private void DisplayRegions(ComboBox box,WorldPorts.Place[] places)
        {
            var labels=places.OrderBy(p=>p.Id).GroupBy(Region).ToDictionary(g=>g.Key,g=>
                $"{g.Key} · {string.Join("、",g.Select(p=>p.Name).Distinct().Take(3))}");
            if (regionNames!=null && labels.SequenceEqual(regionNames)) return;
            regionNames=labels;
            var caption=new FrameworkElementFactory(typeof(TextBlock));
            caption.SetBinding(TextBlock.TextProperty,new Binding { Converter=new RegionCaption(labels) });
            box.ItemTemplate=new DataTemplate {VisualTree=caption};
        }

        private sealed class RegionCaption(IReadOnlyDictionary<string,string> labels):IValueConverter
        {
            public object Convert(object value,Type type,object parameter,CultureInfo culture)=>
                value is string key?labels.GetValueOrDefault(key,key):"";
            public object ConvertBack(object value,Type type,object parameter,CultureInfo culture)=>Binding.DoNothing;
        }
    }
}
