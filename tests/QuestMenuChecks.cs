using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static async Task QuestMenus(string root,string work)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        var valentina=stories.Tasks[30302];
        Expect(valentina is {Role:0,Chapter:"瓦倫蒂娜",Type:2},"R25.a H 任務身分不同，不能沿用人物對照");
        var ports=WorldPorts.Locations;
        var side=stories.Tasks[45301];
        var hero=stories.Tasks[52101];
        var crew=stories.Tasks[12001];
        var fixture=new MenuFixture();
        var crossRegion=fixture.Add(side,[ports[104],ports[237]]);
        var havana=fixture.Add(valentina,[ports[237]]);
        var earlierHavana=fixture.Add(stories.Tasks[30301],[ports[237]]);
        var undisclosed=fixture.Add(valentina,[]);
        var undisclosedAtKnownPort=fixture.Add(valentina,[ports[237]],visibleGoals:[]);
        var wrongChapter=fixture.Add(valentina with {Chapter="其他章節"},[ports[237]]);
        var wrongId=fixture.Add(valentina with {Id=30303},[ports[237]]);
        var main=fixture.Add(hero,[]);
        fixture.Add(crew,[]);
        var branch=fixture.Add(side,[ports[104]],new StoryProof(Initial:true,Ready:false,ChoiceRule:true).Decide(true),
            [new(StoryNode.Task(side),StoryNode.Goal(false,4530101),"目標",1,"對照",false)]);
        var unknown=fixture.Add(side,[ports[104]],new StoryProof().Decide(true),
            [new(StoryNode.Task(side),StoryNode.Goal(false,4530102),"目標",2,"對照",false)]);

        var failures=new List<string>();
        void Check(bool valid,string description)
        {
            if (!valid) failures.Add(description);
        }
        fixture.Click("支線");
        var regions=fixture.Box("港區");
        var city=fixture.Box("港口");
        Check(regions.Items.Contains("港區 #1"),"R25.a 阿姆斯特丹港區舊鍵不相容");
        var display=new ContentPresenter {Content="港區 #1",ContentTemplate=regions.ItemTemplate};
        display.Measure(new Size(800,30));
        display.Arrange(new Rect(0,0,800,30));
        Check(VisualTreeHelper.GetChildrenCount(display)==1 &&
            VisualTreeHelper.GetChild(display,0) is TextBlock caption && caption.Text.Contains("阿姆斯特丹"),
            "R25.a 港區 #1 欠缺可辨識的中文港名");
        city.SelectedItem="哈瓦那 #237";
        regions.SelectedItem=$"港區 #{ports[237].Region}";
        Check(Equals(city.SelectedItem,"哈瓦那 #237") && fixture.Accept(havana),
            "R25.a 選擇哈瓦那的所屬港區後應保留有效的港口");
        regions.SelectedItem="港區 #1";
        Check(Equals(city.SelectedItem,"全部") && !city.Items.Contains("哈瓦那 #237"),
            "R25.a 換到不同港區時應撤下失效港口");
        fixture.Click("主線");
        var chapter=fixture.Box("章節");
        chapter.SelectedItem="海岬歌 第一段";
        fixture.Box("主角路線").SelectedItem=hero.RoleLabel;
        Check(Equals(chapter.SelectedItem,"海岬歌 第一段") && fixture.Accept(main),
            "R25.a 選擇同一路線後應保留有效章節");
        fixture.Click("人物任務");
        var person=fixture.MaybeBox("人物");
        var label=person?.Items.Cast<string>().SingleOrDefault(s=>s.Contains("瓦倫蒂娜 #303"));
        Check(label!=null,"R25.a 人物下拉缺少哈瓦那瓦倫蒂娜 #303");
        if (label!=null) person!.SelectedItem=label;
        Check(fixture.Accept(havana) && !fixture.Accept(undisclosed) && !fixture.Accept(wrongChapter) && !fixture.Accept(wrongId),
            "R25.a 瓦倫蒂娜只應關聯有公開哈瓦那及章名證據的支線");
        Check(fixture.Accept(earlierHavana),"R25.a 同一名錄人物及不同結束對話應能反查狩獵專家之一");
        Check(!fixture.Accept(undisclosedAtKnownPort),"R25.a 已知港口不能公開尚未揭露的酒館對話人物");
        fixture.Click("夥伴任務");
        Check(fixture.Box("夥伴").Items.Cast<string>().Any(i=>i.Contains("安德莉亞 #120")),
            "R25.a 夥伴選單缺少安德莉亞");
        fixture.Click("清除篩選");
        Check(fixture.Accept(main) && fixture.Accept(crossRegion) && fixture.Accept(undisclosed),
            "R25.a 清空後應回到所有可見任務");

        fixture.Click("支線");
        var target=fixture.Box("查詢對象");
        fixture.Box("觸發").SelectedItem="已觸發";
        Check(fixture.Accept(crossRegion),"R25.b 已觸發任務應可找到");
        target.SelectedItem="查分支";
        var trigger=fixture.Box("觸發");
        var progress=fixture.Box("路徑狀態");
        var need=fixture.Box("前置");
        Check(Equals(trigger.SelectedItem,"全部") && fixture.Box("港口").Items.Contains("阿姆斯特丹 #104") &&
            !fixture.Box("港口").Items.Contains("哈瓦那 #237"),"R25.b 查分支時應重設狀態並只從目前可見路徑取得選項");
        trigger.SelectedItem="未觸發";
        progress.SelectedItem="尚不可選";
        need.SelectedItem="尚缺";
        Check(fixture.Accept(branch) && !fixture.Accept(unknown) && !fixture.Accept(crossRegion),
            "R25.b 未觸發、尚不可選、尚缺應只命中這條分支");
        progress.SelectedItem="已走";
        Check(!fixture.Accept(branch) && !fixture.Accept(unknown),"R25.b 矛盾交集應為空");
        trigger.SelectedItem="未核對";
        progress.SelectedItem=need.SelectedItem="未核對";
        Check(fixture.Accept(unknown) && !fixture.Accept(branch),"R25.b 未核對應能獨立篩出");
        fixture.Click("清除篩選");
        Check(Equals(target.SelectedItem,"查分支") && fixture.Accept(branch) && fixture.Accept(unknown),
            "R25.b 清空應保留查詢對象並移除狀態條件");
        target.SelectedItem="查任務";
        fixture.CheckKeyboard(Check);
        using (var screen=new Screen(root))
        {
            await screen.Start();
            screen.Click("任務與分支");
            screen.Mode.SelectedIndex=2;
            screen.Field<ComboBox>("任務類別").SelectedItem="支線";
            screen.Field<ComboBox>("查詢對象").SelectedItem="查分支";
            screen.Search.Text="#53204";
            bool Shows(int id)=>screen.List.Items.Cast<object>().Any(x=>x.ToString()!.EndsWith($"#{id}"));
            Check(Shows(5320402) && Shows(5320403),"R25.b 完整流程應有公平的交易的兩個地點分支");
            screen.Field<ComboBox>("港口").SelectedItem="麻六甲 #195";
            Check(Shows(5320402) && !Shows(5320403),"R25.b 麻六甲應命中酒館而排除嘉定驛站");
            screen.Field<ComboBox>("港口").SelectedItem="嘉定 #198";
            Check(Shows(5320403) && !Shows(5320402),"R25.b 嘉定應命中驛站而排除麻六甲酒館");
            foreach (int level in new[]{1,0})
            {
                screen.Mode.SelectedIndex=level;
                screen.Field<ComboBox>("查詢對象").SelectedItem="查分支";
                screen.Search.Text="#53204";
                Check(screen.List.Items.Count==0,$"R25.b 劇透層級 {level} 洩漏本槽未公開的路徑");
            }
        }
        Expect(failures.Count==0,string.Join("\n",failures));
        Console.WriteLine("R25.a/b 通過選單階層、寬窄鍵盤、哈瓦那人物對照和分支狀態交集。");
    }

    private sealed class MenuFixture
    {
        private const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        private static Type Nested(string name)=>typeof(BridgeWindow).GetNestedType(name,BindingFlags.NonPublic)!;
        private readonly IList items=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(Nested("WorldItem")))!;
        private object? instance;
        private object Instance => instance ??= Nested("TaskMenu").GetConstructors(Flags).Single(c=>c.GetParameters().Length==1)
            .Invoke([items]);
        private StackPanel Panel => (StackPanel)Nested("TaskMenu").GetProperty("Panel",Flags)!.GetValue(Instance)!;

        internal object Add(StoryTask task,WorldPorts.Place[] ports,StoryStatus? status=null,StoryEdge[]? route=null,
            int[]? visibleGoals=null)
        {
            var key=Nested("WorldKey").GetConstructors(Flags).Single(c=>c.GetParameters().Length==4)
                .Invoke(["任務",task.Id,0,0]);
            var item=Nested("WorldItem").GetConstructors(Flags).Single(c=>c.GetParameters().Length==4)
                .Invoke([key,task.Name,"",(Func<FrameworkElement>)(()=>new TextBlock())]);
            var choice=Nested("TaskChoice").GetConstructors(Flags).Single(c=>c.GetParameters().Length==5)
                .Invoke([task,ports,false,status??new StoryProof(Active:true).Decide(false),route]);
            if (visibleGoals!=null)
                Nested("TaskChoice").GetProperty("VisibleGoalIds",Flags)?.SetValue(choice,visibleGoals.ToHashSet());
            Nested("WorldItem").GetProperty("Task",Flags)!.SetValue(item,choice);
            items.Add(item);
            return item;
        }

        internal bool Accept(object item)=>(bool)Nested("TaskMenu").GetMethod("Accept",Flags)!.Invoke(Instance,[item])!;
        private static IEnumerable<T> Controls<T>(DependencyObject parent) where T:FrameworkElement
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                if (child is T control) yield return control;
                foreach (var nested in Controls<T>(child)) yield return nested;
            }
        }
        internal ComboBox? MaybeBox(string name)=>Controls<ComboBox>(Panel)
            .SingleOrDefault(v=>AutomationProperties.GetName(v)==name);
        internal ComboBox Box(string name)=>MaybeBox(name)??throw new InvalidOperationException("沒有選單 "+name);
        internal void Click(string name)=>Controls<Button>(Panel).Single(b=>Equals(b.Content,name))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        internal void CheckKeyboard(Action<bool,string> check)
        {
            var window=new Window
            {
                Width=1300,Height=620,Content=Panel,ShowInTaskbar=false,ShowActivated=false,
                WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                var category=Box("任務類別");
                check(!category.IsVisible,"R25.a 寬版應顯示類別按鈕");
                Click("支線");
                Box("港口").SelectedItem="阿姆斯特丹 #104";
                window.Width=760;
                window.UpdateLayout();
                check(category.IsVisible && category.IsTabStop && category.Focusable &&
                    Equals(category.SelectedItem,"支線") && Equals(Box("港口").SelectedItem,"阿姆斯特丹 #104"),
                    "R25.a 縮至窄版後應可鍵盤選類別並保持原港口");
                category.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(category),
                    Environment.TickCount,Key.Down) {RoutedEvent=Keyboard.KeyDownEvent});
                check(Equals(category.SelectedItem,"人物任務") && MaybeBox("港口")==null,
                    "R25.a 方向鍵切人物後應移除港口選項");
            }
            finally {window.Close();}
        }
    }
}
