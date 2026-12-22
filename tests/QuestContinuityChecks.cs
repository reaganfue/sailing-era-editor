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
        foreach (var (id,hero) in new[]{(11001,152),(11002,154),(11003,153),(11004,151),(11005,155)})
            Check(From(id,hero) is [var route58] && route58.Target==new StoryNode("任務",11211) &&
                route58.Place=="威尼斯 · 酒館" && route58.Contact=="丹尼爾·克里特" && route58.Action.Contains("先") &&
                route58.Need.Contains("等級未讀") && route58.Need.Contains("30") && route58.Need.Contains("地點未確認") &&
                route58.Evidence.Contains($"1136_{id-11000}") && route58.Evidence.Contains("113701") &&
                From(id,hero==151?152:151).Length==0,$"R58 精神傳承 #{id} 先查同行話題，再去威尼斯");
        var doctorFrame=live with {Doing=[],Done=[11003],Roles=[new(111,true,24,true),new(108,true,8,false)]};
        QuestExit[] Doctor(StoryFrame f)=>new WorldCatalog(f).NextQuests(new("當局完成",11003),2);
        Check(Doctor(doctorFrame) is [var levels] && levels.Need.Contains("差 6 級") && levels.Need.Contains("未在隊") &&
            Doctor(doctorFrame with {Done=[11003,11211]}).All(e=>e.Target.Id!=11211) &&
            Doctor(doctorFrame with {Doing=[new(11211,1,null,[new(1121101,1,0,false,true)],[])]})
                .Any(e=>e.Step?.Id==1121101 && !e.Action.Contains("若尚未接取")) &&
            !Summary(11003,153,1).Contains("威尼斯"),"R58 同局隊員與等級，已接續當前步驟，已完成與防劇透不重推");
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
        Check(From(32003,155).Any(e=>e.Target.Id==12521 && e.Place=="麻六甲 · 茶館" && e.Need.Contains("離開設施") &&
            e.Contact=="" && e.Need.Contains("加拉瓦") && e.Need.Contains("3201001") &&
            !e.Need.Contains("進入設施後")) && From(15501,155).Any(e=>e.Place.Contains("洛布里") && e.Need.Contains("進入設施後")),
            "R56/R60.a 離開麻六甲茶館與進入洛布里分列，隊員不能當接取人");
        Check(From(32103,155).Any(e=>e.Place=="雷克雅維克 · 酒館" && e.Need.Contains("皮革手套") &&
            e.Need.Contains("離開設施") && e.Need.Contains("3211801")) &&
            From(130033).Any(e=>e.Place=="普利茅斯 · 行政設施" && e.Need.Contains("離開設施")) &&
            From(31203,153).All(e=>!e.Need.Contains("進入設施後") || e.Place!=""),
            "R60.a 離開事件列正確設施和當組物品，未知地點不得指示進入設施");
        var sites=DiscoveryCatalog.Current.Locations;
        // 原表另有長崎府邸及哈瓦那驛站的六個設定，港口設施清單未列，不能當作可前往的地點。
        Check(sites.FacilityEntrances.Count==480 && sites.FacilityExits.Count==126 &&
            !sites.FacilityEntrances.ContainsKey(51001) && !sites.FacilityEntrances.ContainsKey(30309) &&
            !sites.FacilityEntrances.Keys.Intersect(sites.FacilityExits.Keys).Any() &&
            WorldCatalog.EventTiming(new("設施事件",25307),sites.FacilityExits[25307].Single()).Contains("離開設施") &&
            WorldCatalog.EventTiming(new("設施事件",25308),sites.FacilityEntrances[25308].Single()).Contains("進入設施") &&
            WorldCatalog.EventTiming(new("設施事件",25308),"").Contains("未確認"),
            "R60.a 同一座哈瓦那行政設施進出與文字鍵相反，缺地點保留未確認");
        QuestExit Via(int id,int next,int hero)=>From(id,hero).Single(e=>e.Target==new StoryNode("任務",next) && !e.Return);
        Check(Via(51102,51202,151) is var home && home.Place=="堺港 · 府邸" && home.Need.Contains("離開設施") &&
            home.Need.Contains("5110301") && home.Evidence.Contains("5110401") &&
            Via(53103,53204,153).Place=="馬斯喀特 · 商業行會" && Via(53105,53206,153).Need.Contains("5320102") &&
            Via(53105,53207,153).Place=="馬斯喀特 · 商業行會" && Via(52103,522032,152).Place=="馬尼拉 · 碼頭" &&
            Via(522031,522032,152).Need.Contains("52203106") && Via(54101,54201,154).Place.Contains("那霸") &&
            Via(52103,522031,152) is {Place:"",Contact:""} ark && ark.ItemIds().Contains(10068),
            "R60.b 由接取動作倒查設施、入港與缺地點的物品條件");
        Check(Via(55101,55203,155) is var debt && debt.Contact.Contains("猶斯金") &&
            debt.Place=="呂北克 · 商業行會" && debt.Need.Contains("5501301") &&
            Via(55201,55203,155).Evidence.Contains("5501403") && Via(10705,10706,153) is var trip &&
            trip.Place=="突尼斯 · 交易所" && trip.Contact.Contains("威廉") && trip.Need.Contains("分流") &&
            trip.Need.Contains("1074701") && From(32103,155).Any(e=>e.Need.Contains("沃露") && e.Contact==""),
            "R60.b 逐段回查話題與前置人物，條件式對話標為分流候選");
        foreach (var (id,owner) in new[]{(10501,152),(10502,151),(10503,153),(10504,154),(10505,155)})
        foreach (int hero in Enumerable.Range(151,5))
        {
            var music=From(id,hero);
            Check(hero!=owner?music.Length==0:music.Length==3 && music.All(e=>e.Contact=="" &&
                e.Need.Contains("羅瑞斯") && e.Need.Contains("樂手") && e.Need.Contains("音樂室") &&
                e.Need.Contains("天候") && e.Evidence.Contains("前置事件")),
                $"R60.c 蒲公英之歌 #{id} 主角 #{hero} 以對話來源分流，天候與職務分列");
        }
        Check(From(54201,153).Length==0 && From(54201,154).Any(e=>e.Target.Id==54040 &&
            e.Need.Contains("測量員") && e.Need.Contains("旗標 0")) &&
            From(53105,153).Any(e=>e.Target.Id==12824 && e.Place.Contains("東地中海") && e.Need.Contains("範圍")) &&
            From(522032,152).Any(e=>e.Return && e.Step?.Id==5210304 && e.Need.Contains("所羅門王戒指") &&
                e.Need.Contains("航行天數") && e.Need.Contains("港口圖鑑") && e.Evidence.Contains("52217")),
            "R60.c 角色反例、零值、海域範圍與主線結算組");
        QuestExit TraceMain(int goal,int group)
        {
            var progress=new WorldCatalog(live with {Hero=152,Done=[522032],Clues=[new(5221402,true,0)],
                Doing=[new(52103,group,null,[new(goal,group,0,false,true)],[])]});
            var activeGoal=progress.CurrentGoals(new("任務",52103)).Single();
            return progress.NextQuests(new("當局完成",522032),2).Single(e=>e.Return && e.Target.Id==52103 && e.Step==activeGoal);
        }
        Check(TraceMain(5210304,6) is var investigate && investigate.Need.Contains("港口圖鑑") &&
            investigate.Need.Contains("航行天數") && investigate.Need.Contains("所羅門王戒指") &&
            investigate.Need.Contains("拉利貝拉岩石教堂") && !TraceMain(5210303,5).Need.Contains("港口圖鑑"),
            "R60.c 第六組已啟用保留同一結算條件，第五組不可提前推薦");
        var letter=From(109801,155);
        Check(letter.Any(e=>e.Target==new StoryNode("設施事件",55309) && e.Place=="倫敦 · 商業行會" &&
            e.Need.Contains("感謝信") && e.Need.Contains("5530502") && e.Evidence.Contains("10980201") &&
            e.Check.Contains("#5510405")) && letter.All(e=>e.Target.Id!=55307) && From(109801).Length==0,
            "R59.a 物歸原主回查倫敦主線，零值及其他主角不指路");
        var pages=new WorldCatalog(live with {Doing=[],Done=[10706],Items=[new(10136,1),new(10130,0)]});
        Check(pages.NextQuests(new("當局完成",10706),2).Any(e=>e.Target==new StoryNode("一般事件",10756) &&
            e.ItemIds().Order().SequenceEqual(new[]{10130,10131,10133,10134,10136}) && e.Need.Contains("差 1 件") &&
            e.Need.Contains("差 0 件") && e.Need.Contains("件數未讀")) &&
            new[]{55503,55504}.All(id=>From(id,155).Any(e=>e.Target.Id==55539 && e.Evidence.Contains("第 2 組") &&
                e.Need.Contains("工坊記要") && e.Need.Contains("取得歷史未讀") && !e.Need.Contains("背包"))),
            "R59.a 逐件核對手稿，工坊記要只查取得歷史，其他組不能混入");
        foreach (var (id,hero) in new[]{(35101,151),(35401,154),(35501,155)})
            Check(From(id,hero).Single(e=>e.Target==new StoryNode("任務",615201)) is var party &&
                party.Place=="長崎 · 酒屋" && party.Need.Contains("薩熙") && party.Need.Contains("或") &&
                party.Need.Contains("港口狀態") && party.Contact=="" && party.Evidence.Contains("6150102"),
                $"R59.a #{id} 招募獎勵回查組隊支線，替代組分開，隊員不當接取人");
        Check(From(55502,155).Any(e=>e.Target==new StoryNode("議會任務",311) &&
            e.Action.Contains("皇家紡織工匠") && e.Need.Contains("5550401")) &&
            From(55501,155).Any(e=>e.Target==new StoryNode("議會目標",331) && e.Action.Contains("傳奇工匠") &&
                e.Need.Contains("5558601") && e.Need.Contains("5601201")) &&
            From(55501,155).All(e=>e.Target.Kind!="議會任務"),"R59.b 議會開放與目標結算不可互換");
        Check(From(522032,152).Any(e=>e.Target==new StoryNode("書籍",70066) && e.Place.Contains("巴斯拉") &&
            e.Action.Contains("尋戒人") && e.Need.Contains("#5221402") && e.Check.Contains("所羅門王戒指") &&
            e.Evidence.Contains("52215") && e.Check.Contains("#5210304")) &&
            From(522032,152).Any(e=>e.Target==new StoryNode("書籍",70056) && e.Action.Contains("殘破的航海日誌")) &&
            From(522032,153).Length==0,"R59.b 學院書目依同列索引配對，發現物與主線另查");
        Check(From(522032,152).Any(e=>e.Target.Id==70066 && e.Need.Contains("葡萄牙語") &&
            e.Need.Contains("人文 4") && e.Need.Contains("地理 3") && e.Need.Contains("演奏 4") &&
            e.Need.Contains("未讀") && !e.Need.Contains("地理 5")) &&
            From(522032,152).Any(e=>e.Target.Id==70056 && e.Need.Contains("地理 5") && e.Need.Contains("醫術 5")),
            "R59.b 閱讀準備依書籍區分，不借用其他書或存檔值");
        string review=Text(Chart(new WorldCatalog(live with {Doing=[],Done=[50101],Clues=[new(10181,true,0)]}),
            50101,2,null,"當局完成"));
        Check(review.Contains("線索 #10181") && review.Contains("當局持有 是") && review.Contains("方向未確認") &&
            !Summary(50101,153,1).Contains("10181") && From(50101).Length==0 && Summary(11211).Contains("線索 #11101") &&
            Summary(623201).Contains("線索 #6230107"),"R59.c 線索狀態讀回，不能由完成號宣告新線索");
        Check(Summary(12205).Contains("#10140") && Summary(12205).Contains("#10141") &&
            Summary(12205).Contains("分別核對") && Summary(53501).Contains("懸賞") && Summary(624201).Contains("編年史") &&
            Summary(64096).Contains("發現物 #64096") && From(52201).All(e=>e.Target.Id!=52201),
            "R59.c 分開交付分支、開放功能、發現物與編年史，自身接取不循環");
        Check(From(108401).Any(e=>e.Target==new StoryNode("發現物",64037) && e.Place.Contains("黃河下游") &&
            e.Action.Contains("兵馬俑") && e.Need.Contains("線索 #64037") && e.Evidence.Contains("clue_activeCondition_64037")) &&
            From(108401).All(e=>e.Target.Id!=64059) && Summary(108401).Contains("發現物 #64059"),
            "R59.d 古鏡記直接發現物與線索啟用的兵馬俑分開");
        Check(Enumerable.Range(151,5).All(hero=>From(99602,hero).Any(e=>e.Return && e.Target.Id==99601 &&
            e.Step?.Id==9960102 && e.Need.Contains("線索 #99602") && e.Action.Contains("波羅的海北部") &&
            e.Evidence.Contains("9961607"))) &&
            From(522032,152).Any(e=>e.Return && e.Target.Id==52103 && e.Step?.Id==5210304 && e.Need.Contains("#5221402")) &&
            !new WorldCatalog(live with {Doing=[],Done=[99602,99601]}).NextQuests(new("當局完成",99602),2).Any(e=>e.Target.Id==99601),
            "R59.d 分流後線索回查同名任務與上游主線，已完成不重推");
        Check(Summary(25601,153).Contains("#2560703") && !Summary(25601,153).Contains("#2560702") &&
            Summary(12802,152).Contains("#1283603") && !Summary(12802,152).Contains("#1283605") &&
            Summary(12802,152).Contains("人物 #128"),"R59.d 只顯示符合本主角的交付與入隊獎勵候選");
        var chain=Chart(Completed(11003),11003,2,null,"當局完成");
        var expanded=NewView();
        Expander ReviewPanel(WorldCatalog source,int id)=>All(Chart(source,id,2,expanded,"當局完成"))
            .OfType<Expander>().Single(e=>Equals(e.Header,"核對收尾與線索"));
        ReviewPanel(Completed(50101),50101).IsExpanded=true;
        Check(ReviewPanel(new WorldCatalog(live with {Doing=[],Done=[50101],Clues=[new(10181,true,0)]}),50101).IsExpanded &&
            !ReviewPanel(Completed(11211),11211).IsExpanded,"R61.c 同頁更新保留展開狀態，換任務收起");
        Check(Text(chain).Contains("先查同行話題") && Text(chain).Contains("找誰　丹尼爾·克里特") &&
            Text(chain).Contains("去哪裡　威尼斯 · 酒館") && Text(chain).Contains("再查接取話題"),
            "R61 完成名單在原圖按順序核對兩段話題");
        Click(chain,"清單");
        Click(chain,"查看接續任務");
        Check(Text(chain).Contains("昨日病患"),"R61 查看後篇");
        Click(chain,"返回前篇");
        Check(Text(chain).Contains("威尼斯 · 酒館") && Summary(522032,152).Contains("學院書目") &&
            !Summary(522032,152,0).Contains("巴斯拉") && !Summary(99602,153,1).Contains("波羅的海"),
            "R61 返回相同入口並保留劇透分層");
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

    // 64dc32d 清冊中沒有限定收尾且其他關聯仍待查的原始集合。
    private static readonly HashSet<int> Pending58=[
        10201,10706,10752,10762,11001,11002,11003,11004,11005,11211,11301,11302,
        11303,11304,11305,12205,12206,12207,12208,12209,12401,12402,12403,12404,
        12405,12802,13101,15201,25601,35101,35401,35501,50101,50201,51090,51501,
        52090,52201,52401,52402,52403,53090,53501,54090,54501,55204,55501,55502,
        55503,55504,55901,55902,64096,64100,80001,81001,82001,83001,99601,99602,
        107901,108201,108401,109801,521021,522032,615201,623201,624201,627201,998201,5350601,
        5450601,
    ];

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
        var notes=new Dictionary<int,HashSet<string>>();
        var evidence=new Dictionary<int,HashSet<string>>();
        if (Pending58.Count!=73 || !Pending58.IsSubsetOf(rows.Select(t=>t.Id)))
            throw new InvalidOperationException("R61 待查編號不符");
        foreach (int hero in Enumerable.Range(151,5))
        foreach (var task in fixedTasks)
        {
            var onlyNumber=new WorldCatalog(live with {Hero=hero,Doing=[],Done=[task.Id]});
            var paths=onlyNumber.NextQuests(new("當局完成",task.Id),2);
            if (Pending58.Contains(task.Id))
            {
                if (!evidence.TryGetValue(task.Id,out var record)) evidence[task.Id]=record=[];
                foreach (var path in paths)
                    record.Add($"{path.Target}　{path.Action}"+(path.Trigger==null?"":$"（{path.Trigger.Key}）"));
                foreach (string note in onlyNumber.ResolutionNotes(StoryNode.Task(task),2))
                {
                    if (!notes.TryGetValue(task.Id,out var details)) notes[task.Id]=details=[];
                    details.Add(note.TrimEnd('。'));
                }
            }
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
        int linked=Pending58.Count(candidates.Contains);
        int review=Pending58.Count(i=>!candidates.Contains(i) && notes.ContainsKey(i));
        if (linked!=17 || review!=38 || rows.Any(t=>!endings.ContainsKey(t.Id) && !candidates.Contains(t.Id) && !Pending58.Contains(t.Id)) ||
            !notes[12802].Any(s=>s.Contains("1283603")) || !notes[12802].Any(s=>s.Contains("1283611")))
            throw new InvalidOperationException("R61 待查分組、主角分流或原有關聯不符");
        string update=$"原 73 筆中，有其他入口 {linked} 筆，僅有收尾或線索可查 {review} 筆，其餘 {73-linked-review} 筆未找到可指路的引用。";
        if (output==null)
        {
            Console.WriteLine($"UG31 五主角各 345 筆完成編號重播聯集　有候選 {candidates.Count}，有地點欄 {placed.Count}，未連出 {345-candidates.Count}。僅測設定覆蓋。");
            Console.WriteLine("R57 原 55 個起點保留。原 290 筆　"+summary);
            Console.WriteLine("R61 "+update);
            return 0;
        }
        output.WriteLine("# 任務完成後的關聯清冊\n");
        output.WriteLine($"Build {Game.Supported}。以 31d271f 的 55 筆為對照，重播其餘 290 筆。{summary}\n");
        output.WriteLine("各主角單獨給一個完成號，取聯集。表列可能入口，不代表同時開放。回查是其他目標直接引用完成號，或主線、上游支線共用完成對話。末步只列設定，完成號不能證明個別步驟。限定收尾只到指定範圍，沒有任何一筆據此宣告所有故事結束。\n");
        output.WriteLine("用 `dotnet run --project ./tests -c Release -- --quest-continuity` 重播。判準見 [R54–R57](QuestTrackingTdd.md#remaining-quests) 及 [R58–R61](QuestTrackingTdd.md#resolution)。\n");
        output.WriteLine("## 原 73 筆逐項反查\n");
        output.WriteLine("用 64dc32d 的編號固定本批。"+update+"獎勵、發現物及開放功能是設定，未判定實際取得。多個末段分開核對。入口包括物品或組隊事件、議會及書目，無法只靠完成號判定先後。\n");
        output.WriteLine("| 起點 | 末步條件鍵 | 可查的入口或缺口 | 收尾與線索設定 |");
        output.WriteLine("|---|---|---|---|");
        foreach (var t in rows.Where(t=>Pending58.Contains(t.Id)))
        {
            string via=string.Join("<br>",evidence[t.Id].Order(StringComparer.Ordinal));
            string terms=string.Join("、",stories.Goals[t.Objectives.Last()].Conditions);
            string reviewText=notes.TryGetValue(t.Id,out var details)?string.Join("<br>",details.Order(StringComparer.Ordinal)):
                "無已配對的收尾動作或線索";
            output.WriteLine($"| #{t.Id} {t.Name} | {terms} | {(via==""?"後續待查":via)} | {reviewText} |");
        }
        output.WriteLine("\n## 原 290 筆的完整對照\n");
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
