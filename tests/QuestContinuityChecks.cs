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
        WorldCatalog Completed(int id,int hero=153)=>new(live with {Hero=hero,Doing=[],Done=[id]});
        string Summary(int id,int hero=153,int level=2)=>Text(Chart(Completed(id,hero),id,level,null,"當局完成"));
        Check(Summary(910101).Contains("本張懸賞到此結束") && Summary(910101).Contains("#911101") &&
            !Summary(910101,153,0).Contains("#911101") && !Summary(52104,152).Contains("到此結束"),
            "R54.a 自身提交只能證明本張懸賞收尾，低劇透不顯示條件，末章不能推定故事終點");
        QuestExit[] From(int id,int hero=153)=>Completed(id,hero).NextQuests(new("當局完成",id),2);
        foreach (var (hero,expected) in new[]{(151,30305),(152,30303),(153,30306),(154,30304),(155,30307)})
            Check(From(30302,hero) is [var route] && route.Target.Id==expected && route.Place.Contains("哈瓦那") &&
                route.Action.Contains("瓦倫蒂娜") && route.Need.Contains("650") && route.Need.Contains("未讀") &&
                Summary(expected,hero).Contains("好感任務末階"),$"R54.b 酒館第三階依主角 #{hero} 分流");
        Check(From(30101).Any(e=>e.Target.Id==30102) && From(32101).Length==0 &&
            From(32101,155).Any(e=>e.Target.Id==32102 && e.Evidence.Contains("追加內容")) &&
            From(30802).All(e=>e.Target.Id!=108202) && Summary(31203,151).Contains("好感任務末階") &&
            From(31203,151).Length>0,"R54.b 開場接取、其他好感話題、末階另有旁支");
        for (int i=9001;i<=9005;i++)
            Check(From(i) is [var sail] && sail.Target.Id==9006 && sail.Place=="" &&
                sail.Need.Contains("航行天數") && sail.Need.Contains("起算") && sail.Evidence.Contains($"第 {i-9000} 組") &&
                !sail.Evidence.Contains(i==9001?"901301":"901201"),$"R55.a #{i} 只顯示命中的航行條件組");
        var absent=new WorldCatalog(live with {Hero=152,Doing=[],Done=[14103],Roles=[new(114,true,5,false)]});
        Check(absent.NextQuests(new("當局完成",14103),2) is [var epilogue] &&
            epilogue.Target==new StoryNode("港口事件",14122) && epilogue.Place.Contains("拿坡里") &&
            epilogue.Need.Contains("迪特琳德") && epilogue.Need.Contains("未在隊") &&
            epilogue.Contact=="" && epilogue.Evidence.Contains("10118") && From(14103,153).Length==0,
            "R55.a 凱撒之死只接同主角的獎勵事件，在隊不等於接取人");
        Check(From(53202).Any(e=>e.Target.Id==53090 && e.Place.Contains("馬斯喀特") &&
            e.Evidence.Contains("5309001")) && From(53202,151).Length==0 &&
            From(12804).Any(e=>e.Target.Id==12836) && From(55104,155).All(e=>e.Target.Id!=5560801),
            "R55.a 開放話題與懸賞跨線，排除反向及零值引用");
        var harvest=live with {Hero=154,Done=[54202],Doing=[new(54203,1,null,[new(5420301,1,0,false,true)],[])]};
        QuestExit[] ReturnRoutes(StoryFrame f)=>new WorldCatalog(f).NextQuests(new("當局完成",54202),2)
            .Where(e=>e.Target.Id==54104).ToArray();
        Check(ReturnRoutes(harvest) is [var back] && back.Step?.Id==5410407 &&
            back.Need.Contains("#54202 有完成紀錄") && back.Need.Contains("#54203 尚未完成") &&
            back.Need.Contains("#54204 未讀") && back.Action.Contains("回查") &&
            From(54202,153).All(e=>e.Target.Id!=54104),"R55.b 回查三支線匯合處，分清進行、僅見完成號與未知");
        var parent=harvest with {Doing=[new(54104,6,null,[new(5410406,6,0,false,true)],[])]};
        Check(ReturnRoutes(parent) is [var current] && current.Step?.Id==5410406 &&
            ReturnRoutes(parent with {Done=[54202,54104]}).Length==0 &&
            ReturnRoutes(parent with {Doing=[new(54104,1,null,[],[])]}).Length==0 &&
            From(55202,155).Any(e=>e.Step?.Id==5510109) && From(55203,155).Any(e=>e.Step?.Id==5510110) &&
            From(9999601).Any(e=>e.Target.Id==99601) && From(53202).Any(e=>e.Target.Id==53101 &&
                e.Evidence.Contains("共同完成對話")),"R55.b 主線以目前步驟優先，衝突停用，共用對話與直接引用分列");
        Check(Summary(52104,152).Contains("本版主線末章") && Summary(55104,155).Contains("本版主線末章") &&
            !Summary(52104,151).Contains("本版主線末章") && !Summary(55103,155).Contains("本版主線末章") &&
            Summary(10702).Contains("招募線結算") && Summary(12901).Contains("名冊") &&
            !Summary(11211).Contains("招募線結算"),"R54.c 主線末章依同主角章序，招募結算與重逢分開");
        var branches=Chart(Completed(53202),53202);
        Click(branches,"接續任務 53090");
        Check(Text(branches).Contains("找誰　講故事的老者") && Text(branches).Contains("去哪裡　馬斯喀特") &&
            Text(branches).Contains("還缺什麼") && Text(branches).Contains("回查任務"),"R56 話題與主線回查分列在原圖");
        Click(branches,"清單");
        Click(branches,"查看接續任務");
        Check(Text(branches).Contains("海上尋寶"),"R56 從話題開啟任務");
        Click(branches,"返回前篇");
        Check(Text(branches).Contains("找誰　講故事的老者") && !Summary(53202,153,1).Contains("老者"),
            "R56 返回後保留位置，提示模式不顯示後篇");
        var after=Chart(absent,14103,2,null,"當局完成");
        Check(Text(after).Contains("後續事件") && Text(after).Contains("找誰　未確認指定人物") &&
            !All(after).OfType<Button>().Any(b=>Equals(b.Content,"查看接續任務")) &&
            All(after).Any(x=>AutomationProperties.GetName(x)=="任務節點圖"),"R56 僅完成編號也可查看事件，無假任務按鈕");
        Click(after,"清單");
        Check(Text(after).Contains("迪特琳德") && Summary(9001).Contains("去哪裡　觸發位置未確認"),
            "R56 清單保留人物條件，未確認位置不填港口");
        Check(From(51202,151).Any(e=>e.Return && e.Target.Id==51102 && e.Step?.Id==5110202) &&
            From(51202,152).All(e=>e.Target.Id!=51102) && From(12401).All(e=>e.Target.Id!=12402),
            "R55.b 朱印航線是有接取動作的上游支線，同名兄弟支線不得互接");
        var saved=Read(7);
        Check(saved.NextQuests(new("任務",30301),2).Any(e=>e.Target.Id==30302 && e.Need.Contains("目前 200，還差 50")) &&
            saved.NextQuests(new("任務",30802),2).Any(e=>e.Target.Id==30803 && e.Need.Contains("目前 400，還差 250")),
            "R54.b 隔離進度依人物和港口核對好感差額");
        Check(From(32101,155).Any(e=>e.Need.Contains("菲奧娜追加內容") && e.Need.Contains("#3210201") &&
            e.Need.Contains("#3210701") && e.Need.Contains("#3210801") && e.Need.Contains("旗標 0")) &&
            From(30301).All(e=>e.Need.Contains("#5300401") && !e.Need.Contains("#5501903")),
            "R54.b/R56 主卡列本主角的人物出現與開放對話，區分必要、零值和追加內容");
        Check(From(54104,153).Length==0 && From(54104,154).Any(e=>e.Target.Id==54202),
            "R55.a 主角限定的來源不得藉單組事件向別的主角推薦接取");
        Check(From(31203,153).Any(e=>e.Target==new StoryNode("海域事件",35301) && e.Place=="" &&
            e.Action.Contains("戰鬥") && e.Need.Contains("月份")) && From(12803).Any(e=>e.Target==new StoryNode("海域事件",128491)) &&
            !From(31203,153).Any(e=>e.Target==new StoryNode("任務",35301)),
            "R55.a 明示戰鬥的海域事件可獨立查，海域鍵不當座標，禁止按同號接任務");
        Check(From(32003,155).Any(e=>e.Target.Id==12521 && e.Place=="" && e.Need.Contains("觸發時機未確認") &&
            !e.Need.Contains("進入設施後")) && From(15501,155).Any(e=>e.Place.Contains("洛布里") && e.Need.Contains("進入設施後")),
            "R56 無地點或離開設施條件不能指示進入設施");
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
        Audit(null);
    }

    // PR #45 的 5 × 345 完成名單重播聯集。新功能不得改變本輪稽核的分母。
    // 保留符合來源及目標主角的舊出口。0 代表五位皆有，逐主角核對類型和目標。
    private static readonly (int Hero,int From,string Kind,int Target)[] Baseline=[
        (0,10701,"人物",107),(0,10705,"任務",10706),(152,11201,"任務",11202),
        (152,11202,"人物",111),(153,11203,"任務",11204),(153,11204,"人物",111),
        (154,11205,"任務",11206),(154,11206,"人物",111),(151,11207,"任務",11208),
        (151,11208,"人物",111),(155,11209,"任務",11210),(155,11210,"人物",111),
        (152,14101,"任務",14102),(152,14102,"任務",14103),(153,14201,"任務",14202),
        (153,14202,"任務",14203),(154,14301,"任務",14302),(154,14302,"任務",14303),
        (151,14401,"任務",14402),(151,14402,"任務",14403),(155,14501,"任務",14502),
        (155,14502,"任務",14503),(151,15101,"人物",130),(151,15101,"人物",131),
        (153,15301,"人物",130),(154,15401,"人物",130),(154,15401,"人物",131),
        (0,22201,"人物",122),(0,22202,"人物",122),(153,22203,"人物",122),
        (155,22204,"人物",122),(153,25301,"人物",103),(154,25401,"人物",117),
        (151,31203,"任務",35101),(152,31203,"任務",35201),(154,31203,"任務",35401),
        (155,31203,"任務",35501),(152,35201,"人物",116),(153,35301,"人物",116),
        (151,51101,"任務",51102),(151,51101,"任務",51103),(151,51102,"任務",51202),
        (151,51103,"任務",15101),(151,51103,"任務",51104),(151,51104,"任務",51105),
        (151,51105,"任務",25101),(152,52101,"人物",107),(152,52101,"任務",52201),
        (152,52102,"任務",52103),(152,52103,"任務",52104),(152,52103,"任務",522031),
        (152,52103,"任務",522032),(153,53101,"任務",53202),(153,53101,"任務",53203),
        (153,53103,"任務",53105),(153,53103,"任務",53204),(153,53105,"人物",123),
        (153,53105,"任務",53109),(153,53105,"任務",53206),(153,53105,"任務",53207),
        (153,53105,"任務",53208),(153,53204,"任務",53210),(154,54101,"任務",54102),
        (154,54101,"任務",54201),(154,54102,"任務",54103),(154,54103,"任務",54104),
        (154,54104,"任務",54202),(154,54104,"任務",54203),(154,54104,"任務",54204),
        (155,55101,"人物",121),(155,55101,"任務",55102),(155,55101,"任務",55202),
        (155,55101,"任務",55203),(155,55102,"任務",55103),(155,55102,"任務",55204),
        (155,55103,"任務",55104),(155,55201,"任務",55202),(155,55201,"任務",55203),
        (152,522031,"任務",522032)];
    private static readonly HashSet<int> Original=Baseline.Select(e=>e.From).ToHashSet();

    internal static int Audit(TextWriter? output)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        var fixedTasks=stories.Tasks.Values;
        var live=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,null,0,null,null,null,[],[],[],[],[]);
        var rows=fixedTasks.Where(t=>!Original.Contains(t.Id)).OrderBy(t=>t.Id).ToArray();
        if (fixedTasks.Count!=345 || Original.Count!=55 || rows.Length!=290 ||
            rows.Count(t=>t.Type==1)!=3 || rows.Count(t=>t.Type==2)!=186 || rows.Count(t=>t.Type==3)!=101)
            throw new InvalidOperationException("R57 同版起點不符");
        var routes=new Dictionary<int,List<QuestExit>>();
        var endings=new Dictionary<int,string>();
        var candidates=new HashSet<int>();
        var placed=new HashSet<int>();
        foreach (int hero in Enumerable.Range(151,5))
        foreach (var task in fixedTasks)
        {
            var onlyNumber=new WorldCatalog(live with {Hero=hero,Doing=[],Done=[task.Id]});
            var paths=onlyNumber.NextQuests(new("當局完成",task.Id),2);
            foreach (var old in Baseline.Where(e=>e.From==task.Id && (e.Hero==0 || e.Hero==hero)))
                if (!paths.Any(e=>!e.Return && e.Target==new StoryNode(old.Kind,old.Target)))
                    throw new InvalidOperationException($"R57 遺失舊出口 {hero}／{task.Id} → {old.Kind} #{old.Target}");
            if (task.Person?.Captain==true && task.Role!=hero && paths.Length!=0 ||
                paths.Any(e=>onlyNumber.Definition(e.Target) is {Person.Captain:true} t && t.Role!=hero))
                throw new InvalidOperationException($"R57 出現其他主角的路線 {hero}／{task.Id}");
            if (paths.Any(e=>e.Target==StoryNode.Task(task) || e.Evidence.Length==0 || e.Action.Length==0 ||
                e.Check.Length==0 || e.Target.Kind=="任務" && !fixedTasks.Any(t=>t.Id==e.Target.Id)))
                throw new InvalidOperationException($"UG31 無依據出口 {hero}／{task.Id}");
            if (paths.Length>0) candidates.Add(task.Id);
            if (paths.Any(e=>e.Place.Length>0)) placed.Add(task.Id);
            if (!routes.TryGetValue(task.Id,out var found)) routes[task.Id]=found=[];
            found.AddRange(paths);
            string end=onlyNumber.QuestEnding(StoryNode.Task(task),2);
            if (end!="") endings[task.Id]=end;
        }
        if (!Original.IsSubsetOf(candidates) || rows.Count(t=>endings.GetValueOrDefault(t.Id,"").Contains("本張懸賞"))!=101 ||
            rows.Count(t=>endings.GetValueOrDefault(t.Id,"").Contains("好感任務末階"))!=23 ||
            rows.Count(t=>endings.GetValueOrDefault(t.Id,"").Contains("本版主線末章"))!=3 ||
            rows.Count(t=>endings.GetValueOrDefault(t.Id,"").Contains("招募線結算"))!=4)
            throw new InvalidOperationException("R57 原起點遺失或限定收尾與對表結果不符");
        int both=rows.Count(t=>endings.ContainsKey(t.Id) && candidates.Contains(t.Id));
        int ends=rows.Count(t=>endings.ContainsKey(t.Id))-both;
        int links=candidates.Count-Original.Count-both;
        string summary=$"只見限定收尾 {ends} 筆，收尾另有關聯 {both} 筆，只見關聯 {links} 筆，關聯待查 {rows.Length-ends-both-links} 筆。";
        if (output==null)
        {
            Console.WriteLine($"UG31 五主角各 345 筆完成編號重播聯集　有候選 {candidates.Count}，有地點欄 {placed.Count}，未連出 {345-candidates.Count}。僅測設定覆蓋。");
            Console.WriteLine("R57 原 55 個起點保留。原 290 筆　"+summary);
            return 0;
        }
        output.WriteLine("# 任務完成後的關聯清冊\n");
        output.WriteLine($"Build {Game.Supported}。以 31d271f 的 55 筆為對照，重播其餘 290 筆。{summary}\n");
        output.WriteLine("各主角單獨給一個完成號，取聯集。表列可能入口，不代表同時開放。回查是其他目標直接引用完成號，或主線、上游支線共用完成對話。末步只列設定，完成號不能證明個別步驟。限定收尾只到指定範圍，沒有任何一筆據此宣告所有故事結束。\n");
        output.WriteLine("用 `dotnet run --project ./tests -c Release -- --quest-continuity` 重播。判準見 [R54–R57](QuestTrackingTdd.md#remaining-quests)。\n");
        output.WriteLine("| 編號 | 任務 | 末步與條件類型 | 限定收尾 | 其他關聯與可查地點 |");
        output.WriteLine("|---:|---|---|---|---|");
        foreach (var t in rows)
        {
            string end=endings.GetValueOrDefault(t.Id,"");
            string scope=end.Contains("本張懸賞")?"本單提交":end.Contains("好感任務末階")?"好感第三階":
                end.Contains("本版主線末章")?"本版主線末章":end.Contains("招募線結算")?"招募線結算":"未確認";
            int last=t.Objectives.LastOrDefault();
            string terms=string.Join("、",stories.Goals[last].Conditions.Where(stories.Conditions.ContainsKey)
                .SelectMany(k=>stories.Conditions[k].Types).Distinct().Select(StoryCondition.Label));
            string routesText=string.Join("、",routes[t.Id].Select(e=>(e.Return?$"回查 #{e.Target.Id}／#{e.Step?.Id}":e.Target.ToString())+
                (e.Place==""?"":" · "+e.Place)+(e.Contact==""?"":" · "+e.Contact)).Distinct().Order(StringComparer.Ordinal));
            output.WriteLine($"| {t.Id} | {t.Name} | #{last} {terms} | {scope} | {(routesText==""?"待查":routesText)} |");
        }
        return 0;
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
