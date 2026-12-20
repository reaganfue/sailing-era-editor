using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private const int TaskQuery=18,StoryEvents=19;
    private sealed record TaskChoice(StoryTask? Definition,WorldPorts.Place[] Ports,bool Guild)
    {
        internal bool Matches(string tag)=>Definition?.Matches(tag)??(tag=="全部" || tag==(Guild?"委託":"未分類"));
    }

    // 只對本次來源和劇透層級可見的候選產生選單。寬窄版共用同一個選取。
    private sealed class TaskMenu
    {
        private readonly List<WorldItem> items;
        internal event Action? Changed;
        private readonly Grid wide=new();
        private readonly ComboBox category,more;
        private readonly StackPanel fields=new();
        private readonly List<Button> buttons=new();
        private bool busy;
        private string Tag=>category.SelectedItem as string??"全部";
        private string first="",second="";
        private readonly string[] direct=["全部","主線","支線","人物任務","夥伴任務"];
        internal StackPanel Panel { get; }

        internal TaskMenu(List<WorldItem> tasks)
        {
            items=tasks;
            string[] others=["委託","懸賞","未分類"];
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
            Panel=Stack(wide,narrow,fields);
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

        internal void Reset()
        {
            busy=true;
            category.SelectedIndex=0;
            busy=false;
            ResetFields();
        }

        private static string Region(WorldPorts.Place place)=>$"港區 #{place.Region}";
        private static string Port(WorldPorts.Place place)=>$"{place.Name} #{place.Id}";
        private bool AcceptRegion(WorldPorts.Place place)=>first=="" || Region(place)==first;
        internal bool Accept(WorldItem item)
        {
            if (item.Task is not { } t || !t.Matches(Tag)) return false;
            if (Tag=="支線") return first=="" && second=="" ||
                t.Ports.Any(p=>AcceptRegion(p) && (second=="" || Port(p)==second));
            return (first=="" || t.Definition?.RoleLabel==first) && (second=="" || t.Definition?.Chapter==second);
        }

        private void ResetFields()
        {
            busy=true;
            first=second="";
            fields.Children.Clear();
            more.SelectedIndex=direct.Contains(Tag)?0:more.Items.IndexOf(Tag);
            foreach (var b in buttons)
            {
                bool on=Equals(b.Content,Tag);
                b.Background=Ink(on?Teal:"#EFF5F6");
                b.Foreground=Ink(on?"#FFFFFF":Dark);
            }
            var available=items.Select(i=>i.Task!).Where(t=>t.Matches(Tag)).ToArray();
            var defs=available.Select(t=>t.Definition).OfType<StoryTask>().ToArray();
            bool side=Tag=="支線";
            string label=Tag switch { "主線"=>"主角路線","支線"=>"港區","人物任務"=>"人物","夥伴任務"=>"夥伴",_=>"" };
            var places=available.SelectMany(t=>t.Ports).DistinctBy(p=>p.Id).ToArray();
            string[] Options(IEnumerable<string> values)=>values.Where(v=>v!="").Distinct().Order().Prepend("全部").ToArray();
            var primary=Options(side?places.Select(Region):defs.Select(d=>d.RoleLabel));
            if (label!="" && (primary.Length>1 || Tag=="主線"))
            {
                var a=Menu(label,primary);
                a.SelectedIndex=0;
                var b=Menu(side?"港口":"章節",Array.Empty<string>());
                void Children()
                {
                    var values=Options(side?places.Where(AcceptRegion).Select(Port):
                        defs.Where(d=>first=="" || d.RoleLabel==first).Select(d=>d.Chapter));
                    b.ItemsSource=values;
                    b.SelectedIndex=0;
                    b.IsEnabled=values.Length>1;
                }
                Children();
                var left=Stack(Note(label),a);
                fields.Children.Add(Tag is "主線" or "支線"?Split(left,Stack(Note(side?"港口":"章節"),b),50):left);
                a.SelectionChanged+=(_,_)=>
                {
                    if (busy) return;
                    busy=true;
                    first=a.SelectedIndex>0?(string)a.SelectedItem:"";
                    second="";
                    Children();
                    busy=false;
                    Changed?.Invoke();
                };
                b.SelectionChanged+=(_,_)=>
                {
                    if (busy) return;
                    second=b.SelectedIndex>0?(string)b.SelectedItem:"";
                    Changed?.Invoke();
                };
            }
            busy=false;
        }
    }
}
