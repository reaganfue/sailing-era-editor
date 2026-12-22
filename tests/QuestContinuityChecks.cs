using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SailingEra;

internal static class QuestContinuityChecks
{
    private static void Check(bool passed,string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine(message+" 通過");
    }

    internal static void Run(string root)
    {
        WorldCatalog Read(int slot)=>new(new SaveFile(File.ReadAllBytes(Path.Combine(root,"PlayerData",slot.ToString())),slot),RoleNames.Hero);
        var c=Read(4);
        var gift=new StoryNode("目標",5010101);
        var details=c.GuideStep(new("任務",50101),gift,2).Details;
        Check(details.Any(s=>s.Contains("變數反查") && s.Contains("物品 #33012") && s.Contains("5010101") && !s.Contains("5010102")) &&
            details.Any(s=>s.Contains("線索 #10181") && Enumerable.Range(5010101,4).All(i=>s.Contains(i.ToString()))) &&
            !c.GuideStep(new("任務",50101),gift,0).Details.Any(s=>s.Contains("變數反查")),
            "R49.a 個別物品和共用線索可反查到對應目標，提示不列反查");
        var map=c.Bindings(false)!;
        var fixedTasks=DiscoveryCatalog.Current.Stories.Tasks.Values;
        Check(fixedTasks.Count==345 && fixedTasks.SelectMany(t=>t.GoalIds).Distinct().Count()==1035 &&
            fixedTasks.All(t=>t.GoalIds.All(id=>map.Steps[(StoryNode.Task(t),new("目標",id))].Any())) &&
            map.Subjects[new("物品",33012)].Any(x=>x.Goal==gift && !x.Extra && x.Group==1 &&
                x.Key=="TaskObjective_Condition_5010101" && x.Clause==1 && x.Term==1) &&
            !map.Steps[(new("委託",50101),gift)].Any(),"R49.a 固定目標逐鍵可查，委託不可冒用");
        var rootTask=new StoryNode("任務",11203);
        Check(c.Status(rootTask).Done==true && !c.CurrentGoals(rootTask).Any(),"R49.b 前篇完成沒有待辦步驟");
        var live=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,null,0,null,null,null,
            [new(11204,1,null,[new(1120401,1,0,false,true)],[])],[11203],[],[],[]);
        var sequel=new StoryNode("任務",11204);
        var active=new WorldCatalog(live);
        var gifts=new WorldCatalog(live with {Doing=[new(50101,1,null,[new(5010101,1,0,false,true)],[])]});
        var hints=Chart(gifts,50101,0);
        Click(hints,"查變數");
        var full=Chart(gifts,50101);
        Click(full,"查變數");
        Check(!Text(hints).Contains("TaskObjective_Condition_") &&
            Text(full).Contains("TaskObjective_Condition_5010101"),"UG21 查變數必須依劇透層級過濾條件原鍵");
        var giftFrame=live with {Doing=[new(50101,1,null,Enumerable.Range(5010101,4)
            .Select(i=>new StoryObjective(i,1,0,i==5010101,i!=5010101)).ToArray(),[])],Items=[new(33006,1)]};
        string existing=Text(Chart(new WorldCatalog(giftFrame),50101));
        Check(existing.Contains("背包已有「月桂花冠」") && existing.Contains("先查任務簿") &&
            !existing.Contains("到達後搜尋") && Text(Chart(new WorldCatalog(giftFrame with {Items=[new(33006,0)]}),50101))
                .Contains("到達後搜尋"),"UG28 持有未結算的禮物不再叫玩家前往木箱");
        var conflict=new WorldCatalog(live with {Done=[11203,11204]});
        Check(active.CurrentGoals(sequel).Single().Id==1120401 &&
            !new WorldCatalog(live with {Doing=[new(11204,1,null,[new(1120401,2,0,false,true)],[])]}).CurrentGoals(sequel).Any() &&
            !new WorldCatalog(live with {Doing=[new(11204,1,null,[],[new(1120401,1,0,false,true)])]}).CurrentGoals(sequel).Any() &&
            !conflict.CurrentGoals(sequel).Any() && conflict.Status(sequel).Progress=="未核對" &&
            conflict.Status(sequel).Evidence.Contains("衝突") && active.Status(rootTask).Done!=true,
            "R49.c/R50.a 只用同局同組目標，完成名單不推定固定任務，進行與完成衝突停止導引");
        string Hint(WorldCatalog sample,int task,int level)=>(string)typeof(BridgeWindow)
            .GetMethod("QuestHint",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!
            .Invoke(null,[sample,new StoryNode("任務",task),level])!;
        string previous=Hint(c,11203,2);
        Check(previous.Contains("的里雅斯德") && previous.Contains("酒館") && previous.Contains("若") &&
            !previous.Contains("東南海域") && !Hint(c,11203,0).Contains("酒館") &&
            !Hint(Read(7),11207,2).Contains("酒館"),"UG26–28 已完成前篇提示接取點，保留防劇透及已同行例外");
        Check(Hint(active,11203,2).Contains("東南海域") && !Hint(active,11203,2).Contains("酒館") &&
            !Hint(conflict,11203,2).Contains("東南海域") && !Hint(conflict,11203,2).Contains("酒館"),
            "UG28 續篇已接用當局目標，衝突不可推進");
        var side=new WorldCatalog(live with {Doing=[new(53103,5,null,[new(5310305,5,0,false,true)],[]),
            new(53204,2,null,[new(5320402,2,0,false,true)],[])]});
        var chart=Chart(side,53103);
        string action=Text(chart);
        Check(action.Contains("去哪裡") && action.Contains("找誰") && action.Contains("還缺什麼") &&
            action.Contains("麻六甲 · 茶館") && action.Contains("水手") && action.Contains("如何確認"),
            "UG29 主線與支線共用地點、對象、缺口及回讀說明");
        var doctor=Chart(c,11203);
        Check(Text(doctor).Contains("的里雅斯德 · 酒館") && Text(doctor).Contains("兩副面孔的人之二"),
            "UG29 末端保留前篇接續提示");
        Click(doctor,"接續任務 11204");
        Check(Text(doctor).Contains("111002") && Text(doctor).Contains("設施事件 #1111"),"UG29 由候選接取點核對條件來源");
        Check(Text(doctor).Contains("「送醫生回到威尼斯」後的接續對話") && Text(doctor).Contains("進入設施") &&
            Text(doctor).Contains("主角") && !Text(doctor).Contains("找丹尼爾接取"),
            "UG29 無反應時回查前篇具體步驟，不把對話角色誤當接取人");
        Click(doctor,"清單");
        Check(Text(doctor).Contains("設施事件 #1111"),"UG29 切清單仍是同一接續點");
        Click(doctor,"查看接續任務");
        Check(Text(doctor).Contains("解救丹尼爾"),"UG29 接續點打開後篇流程");
        Click(doctor,"返回前篇");
        Check(Text(doctor).Contains("設施事件 #1111"),"UG29 返回原接續點");
        Check(!Text(Chart(c,11203,0)).Contains("111002"),"UG29 防劇透不洩漏對話鍵");
        var secondGoal=c.Definition(sequel)!.Objectives.Skip(1).Select(i=>new StoryNode("目標",i)).First();
        var parallel=new WorldCatalog(live with {Doing=[new(11204,1,null,
            [new(1120401,1,0,false,true),new(secondGoal.Id,c.Objective(secondGoal)!.Group,0,false,true)],[])]});
        var state=NewView();
        var concurrent=Chart(parallel,11203,2,state,"當局完成");
        var entries=All(concurrent).OfType<Button>().Where(b=>Equals(b.Content,"查看接續任務")).ToArray();
        Check(entries.Length==2,"UG29 同後篇的兩個啟用目標分列");
        entries[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Selected(FrameworkElement page)=>All(page).Any(e=>AutomationProperties.GetName(e)=="選取步驟 "+secondGoal.Id);
        Check(Selected(concurrent),"UG29 由第二個接續點開啟時定位第二個目標");
        var reloaded=Chart(parallel,11203,2,state,"當局完成");
        Check(Selected(reloaded) && All(reloaded).OfType<Button>().Any(b=>Equals(b.Content,"返回前篇")),
            "UG30 同局重繪保留接續目標");
        Check(!Text(Chart(conflict,11203,2,state,"當局完成")).Contains("正在查看") &&
            !Selected(Chart(parallel,11203,2,state,"當局完成")),"UG30 同號衝突撤回子頁，不可下一批自行復活");
        ResearchChecks.RecruitmentMenus(c,Read(7));
        Check(Hint(active,11203,2).Contains("同號候選") && !previous.Contains("同號候選"),
            "UG27 當局僅見完成編號時，第一層即說明候選限制");
        var savedEnd=new WorldCatalog(live with {Doing=[],Done=[11203,11204]});
        var reward=savedEnd.NextQuests(sequel,2);
        Check(reward.Any(e=>e.Target==new StoryNode("人物",111) && e.Place.Contains("威尼斯") &&
            e.Need.Contains("111302")) && savedEnd.NextQuests(rootTask,2).Any(e=>e.Target==new StoryNode("人物",111)) &&
            !new WorldCatalog(savedEnd.Frame! with {Roles=[new(111,true,1,false)]}).NextQuests(sequel,2).Any() &&
            !new WorldCatalog(live with {Hero=152,Doing=[]}).NextQuests(rootTask,2).Any(),
            "UG24/25 兩篇完成要接加入事件，已持有未同行或其他主角不指路");
        Check(!new WorldCatalog(live with {Doing=[],Roles=[new(111,true,1,false)]}).NextQuests(rootTask,2).Any() &&
            !Text(Chart(new WorldCatalog(live with {Doing=[],Roles=[new(111,true,1,false)]}),11203)).Contains("若尚未接取"),
            "UG23 只有前篇與持有證據，也不能再推薦首次招募");
        var key=new StoryNode("任務",53105);
        var fork=new WorldCatalog(live with {Done=[53105],Doing=[]});
        Check(fork.NextQuests(key,2).Where(n=>n.Target.Kind=="任務").Select(n=>n.Target.Id).ToHashSet()
            .IsSupersetOf([53206,53207]) && !fork.NextQuests(new("委託",53105),2).Any() &&
            !fork.NextQuests(key,1).Any(),"UG28 支線雙出口不合併，也不借給同號委託或低劇透層");
        foreach (int hero in Enumerable.Range(151,5))
        {
            var links=Recruitment.Routes(111).Single(r=>r.Hero==hero && r.TaskLinks.Length==2).TaskLinks;
            var opening=links.Single(r=>r.Kind==RecruitmentKind.Prerequisite).Task;
            var second=links.Single(r=>r.Kind==RecruitmentKind.Continuation).Task;
            var sample=new WorldCatalog(live with {Hero=hero,Doing=[],Done=[opening]});
            Check(sample.NextQuests(new("當局完成",opening),2).Single(e=>e.Target.Id==second).Place.Contains("的里雅斯德"),
                $"UG25 主角 #{hero} 只接自己的續篇 #{second}");
        }
        var candidates=new HashSet<int>();
        var placed=new HashSet<int>();
        foreach (int hero in Enumerable.Range(151,5))
        foreach (var task in fixedTasks)
        {
            var onlyNumber=new WorldCatalog(live with {Hero=hero,Doing=[],Done=[task.Id]});
            var paths=onlyNumber.NextQuests(new("當局完成",task.Id),2);
            if (paths.Any(e=>e.Target==StoryNode.Task(task) || e.Evidence.Length==0 || e.Action.Length==0 ||
                e.Check.Length==0 || e.Target.Kind=="任務" && !fixedTasks.Any(t=>t.Id==e.Target.Id)))
                throw new InvalidOperationException($"UG31 無依據出口 {hero}／{task.Id}");
            if (paths.Length>0) candidates.Add(task.Id);
            if (paths.Any(e=>e.Place.Length>0)) placed.Add(task.Id);
        }
        Console.WriteLine($"UG31 五主角各 345 筆完成編號重播聯集　有候選 {candidates.Count}，有地點欄 {placed.Count}，未連出 {345-candidates.Count}。僅測設定覆蓋。");
    }

    private static object NewView()=>Activator.CreateInstance(typeof(BridgeWindow).GetNestedType("QuestView",BindingFlags.NonPublic)!)!;
    private static FrameworkElement Chart(WorldCatalog c,int task,int level=2,object? state=null,string kind="任務")
    {
        var window=typeof(BridgeWindow);
        return (FrameworkElement)window.GetMethod("QuestSop",BindingFlags.NonPublic|BindingFlags.Static)!
            .Invoke(null,[c,new StoryNode(kind,task),null,level,(Action)(()=>{}),state??NewView(),null,"返回任務列表"])!;
    }
    private static IEnumerable<FrameworkElement> All(FrameworkElement parent)
    {
        yield return parent;
        foreach (var item in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
            foreach (var child in All(item)) yield return child;
    }
    private static string Text(FrameworkElement view)=>string.Join("\n",All(view).OfType<TextBlock>().Select(t=>t.Text));
    private static void Click(FrameworkElement view,string label)=>All(view).OfType<Button>()
        .Single(b=>AutomationProperties.GetName(b)==label || Equals(b.Content,label))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
