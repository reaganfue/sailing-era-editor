
using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal static class RecruitmentChecks
{
    internal static void Run(string root)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        var before=Slot(root,4);
        var after=Slot(root,7);
        var failures=new List<string>();
        void Check(bool ok,string reason)
        {
            if (!ok) failures.Add(reason);
        }

        var daniel=Recruitment.Routes(111);
        (int Hero,int First,int Second,int Trigger,int Grant)[] cases=
        [
            (152,11201,11202,1104,1107), (153,11203,11204,1111,1114), (154,11205,11206,1118,1121),
            (151,11207,11208,1125,1128), (155,11209,11210,1132,1135)
        ];
        foreach (var (hero,first,second,trigger,grant) in cases)
        {
            var path=daniel.SingleOrDefault(route=>route.Grant.Event is {Source:"設施事件"} e && e.Id==grant);
            var entry=path?.TaskLinks.SingleOrDefault(link=>link.Task==second && link.Kind==RecruitmentKind.Continuation);
            Check(path is not null && path.Hero==hero && path.TaskLinks.Length==2 && entry is not null &&
                entry.Entry?.Id==trigger && entry.Entry.Location.Contains("設施 #14402") &&
                path.Grant.Event!.Location.Contains("設施 #14202") &&
                Recruitment.ForTask(stories.Tasks[first]).Any(link=>link is {Kind:RecruitmentKind.Prerequisite,Role:111} &&
                    link.Hero==hero && link.Goal==first*100+2) &&
                Recruitment.ForTask(stories.Tasks[second]).Any(link=>link is {Kind:RecruitmentKind.Continuation,Role:111} &&
                    link.Hero==hero && link.Goal==second*100+2),$"UG06/07 丹尼爾 #{hero} 前篇、續篇、接取及入隊地點");
        }
        var andrea=Recruitment.Routes(120).Where(route=>route.Grant.Meeting?.Topic==1200101)
            .OrderBy(route=>route.Grant.Part).ToArray();
        Check(andrea.Select(route=>route.Hero).SequenceEqual([152,153,154,151,155]) &&
            andrea.All(route=>route.Grant.Meeting is {Role:120,Port:107} && route.TaskLinks.Length==0) &&
            Recruitment.Routes(316).Length==0 &&
            Recruitment.ForTask(stories.Tasks[12001]).Select(link=>link.Kind).SequenceEqual([RecruitmentKind.Related]),
            "UG06/07 加萊五條及同名對照，海風佳餚保留關聯");
        var phases=Recruitment.Routes(115).Where(route=>route.Grant.Meeting?.Topic==4510701).ToArray();
        Check(phases.Select(route=>route.Grant.Meeting!.Phase).Order().SequenceEqual(new[]{"開場","結束後"}.Order()),
            "UG07 同話題的開場和結束後各自可查");
        var changes=Recruitment.ForTask(stories.Tasks[11211]);
        Check(changes.Any(x=>x is {Role:111,Goal:1121104,Kind:RecruitmentKind.Departure}) &&
            changes.Any(x=>x is {Role:111,Goal:1121105,Kind:RecruitmentKind.Reunion}) &&
            changes.All(x=>!x.IsJoining) &&
            Recruitment.ForTask(stories.Tasks[13101]).All(x=>!x.IsJoining),
            "UG06 離隊、回歸及狐狸的安排不算首次入隊");
        Check(Recruitment.ForTask(stories.Tasks[11203] with {Dynamic=true}).Length==0 &&
            Recruitment.Routes(128).All(route=>route.Grant.Meeting?.Topic!=1280901),
            "UG06 同號委託及主持人的獎勵不算入隊");
        Check(Recruitment.State(before,111) is {Kind:RecruitmentState.Unknown,Roster:"名冊未列入"} &&
            Recruitment.State(after,111) is {Kind:RecruitmentState.Joined,Roster:"同行"} &&
            Recruitment.State(before,131) is {Kind:RecruitmentState.Joined,Roster:"同行"} &&
            Recruitment.State(before,316) is {Kind:RecruitmentState.Unknown},
            "UG23 隔離名冊與前置已完成證據分開");
        var member=before.Members[131];
        before.Members[131]=member with {Languages=member.Languages with {InTeam=false}};
        Check(Recruitment.State(before,131) is {Kind:RecruitmentState.Joined,Roster:"持有，未同行"},
            "UG23 持有未同行仍屬已入隊");
        before.Scanned["持有角色"]=null;
        Check(Recruitment.State(before,131) is {Kind:RecruitmentState.Unknown,Roster:"名冊未核對"},
            "UG23 名冊缺讀不可沿用舊持有");
        Check(Recruitment.State(after,111,new(true,true,"合成離隊證據")) is {Kind:RecruitmentState.Unknown} &&
            Recruitment.State(before,111,new(false,false,"合成首次加入紀錄")) is {Kind:RecruitmentState.Unknown},
            "UG08 歷史與同行衝突、名冊缺讀均保留未確認");
        var original=Slot(root,4);
        Check(Recruitment.State(original,111,new(false,false,"合成首次加入紀錄")) is {Kind:RecruitmentState.NotJoined} &&
            Recruitment.State(original,111,new(true,true,"合成離隊紀錄")) is {Kind:RecruitmentState.Departed},
            "UG08 名冊未列入且另有同源歷史證據才區分未入隊與已離隊");
        Page(root,failures);
        if (failures.Count!=0) throw new InvalidOperationException(string.Join("\n",failures));
        Console.WriteLine("UG06–09、23 通過入隊對象、五主角路線、話題階段、應用名冊、人物詳情與劇透對照。");
    }

    private static void Page(string root,List<string> failures)
    {
        var catalog=Slot(root,4);
        string Read(int role,int level,int selection=-1)
        {
            var panel=new System.Windows.Controls.StackPanel();
            var followed=new List<int>();
            BridgeWindow.CrewDetails(panel,catalog,role,_=>{},selection,_=>{},level,followed.Add);
            if (role==111 && level==0)
            {
                var buttons=panel.Children.OfType<System.Windows.Controls.Button>().ToArray();
                var visible=buttons.SingleOrDefault(button=>Equals(button.Content,"查看任務 #11203"));
                visible?.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if (!followed.SequenceEqual([11203]) || buttons.Any(button=>Equals(button.Content,"查看任務 #11204")))
                    failures.Add("UG09 提示只可跳轉到已公開且可唯一配對的固定任務");
            }
            IEnumerable<string> Text(System.Windows.DependencyObject value)
            {
                if (value is System.Windows.Controls.TextBlock block) yield return block.Text;
                foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(value).OfType<System.Windows.DependencyObject>())
                    foreach (string text in Text(child)) yield return text;
            }
            return string.Join("\n",Text(panel));
        }
        string hint=Read(111,0);
        if (!hint.Contains("入隊狀態") || !hint.Contains("名冊未列入") || !hint.Contains("#11203") ||
            hint.Contains("#11204") || hint.Contains("RoleLeave_GameAction_1139") || hint.Contains("對話 #111401"))
            failures.Add("UG08 丹尼爾提示列名冊與公開前篇，收回續篇、入口和動作");
        string full=Read(111,2);
        if (!full.Contains("入隊續篇") || !full.Contains("#11204") || !full.Contains("下一步") ||
            !full.Contains("的里雅斯德 · 酒館") || !full.Contains("RoleLeave_GameAction_1139"))
            failures.Add("UG08 丹尼爾完整流程列本槽續篇接取候選與獨立離隊設定");
        if (!Read(111,2,0).Contains("入隊前置　兩副面孔的人之一 #11201"))
            failures.Add("UG09 切換其他主角後同步顯示其自己的前置任務");
        string andrea=Read(120,2,4);
        if (!andrea.Contains("菲奧娜") || !andrea.Contains("查閱路線") || !andrea.Contains("加萊") ||
            !andrea.Contains("海風佳餚") || Read(316,2).Contains("話題 #1200101"))
            failures.Add("UG09 安德莉亞可查五路與原關係，同名酒館人物獨立");
    }

    private static WorldCatalog Slot(string root,int slot)=>
        new(new WorldVariableChecks.Sample(root,slot).FileCopy(),RoleNames.Hero);
}
