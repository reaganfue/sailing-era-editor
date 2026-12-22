using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SailingEra;

internal static class QuestActionChecks
{
    private static WorldCatalog Read(int[] pairs,StoryStock[]? stock=null,StoryClue[]? clues=null,int[]? done=null) =>
        new(new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,null,0,null,null,null,
            pairs.Chunk(2).Select(pair=>
            {
                int group=pair[1] switch {5310305=>5,5310306=>6,5320402=>2,5320403=>3,_=>1};
                return new StoryMission(pair[0],group,null,[new(pair[1],group,0,false,true)],[]);
            }).ToArray(),
            done??[],stock??[],[],clues??[]));

    private static QuestAction Guide(WorldCatalog catalog,int task,int goal,int level=1) =>
        catalog.QuestStep(new("任務",task),new("目標",goal),level);

    private static string Landmark(WorldCatalog catalog,int task,int goal,int level) =>
        catalog.QuestLandmark(new("任務",task),new("目標",goal),level);

    internal static void Run(string root)
    {
        QuestContinuityChecks.Run(root);
        var failures=new List<string>();
        void Verify(string id,bool passed)
        {
            if (!passed) failures.Add(id);
            Console.WriteLine(id+" "+(passed?"通過":"失敗"));
        }
        var william=Read([10702,1070201]);
        var next=Guide(william,10702,1070201,0);
        var completed=Guide(Read([],done:[10702]),10702,1070201,0);
        Verify("R23.a NextAction 送威廉去休達且完成後撤下行動",
            next.Action.Contains("威廉") && next.Action.Contains("休達") && next.Check.Length>0 && completed.Action=="");

        var treasure=Read([53090,5309001],clues:[new(10178,true,0)]);
        var point=Guide(treasure,53090,5309001,0);
        var hidden=Guide(Read([53090,5309001]),53090,5309001,0);
        var parallel=Read([50101,5010101]);
        var unclear=Enumerable.Range(5010101,4).Select(id=>Guide(parallel,50101,id,2));
        Verify("R23.b TreasurePoint 第烏獨立格座標且拒絕重複追蹤值",
            point.Action.Contains("第烏") && point.Action.Contains("九棵椰樹") &&
            point.Point==new AtlasKey(AtlasKind.Treasure,10178) && point.Position.Contains("25465.2") &&
            point.Position.Contains("9410.8") && point.Position.Contains("710，182") &&
            hidden.Point==null && hidden.Position=="" && unclear.All(g=>g.Point==null) &&
            treasure.QuestReadKeys(new("目標",5309001)).Contains(new("線索",10178)));
        var picked=Read([53090,5309001],stock:[new(10178,1)],clues:[new(10178,true,0)]);
        var found=Guide(picked,53090,5309001,0);
        Verify("R23.c MissingProof 沒有挖掘證據時請核對海域劇情",
            point.Check.Contains("海域劇情") && point.Check.Contains("挖掘與完成狀態仍待核對") &&
            found.Action.Contains("取寶後的對話") && found.Detail.Contains("背包已有") && found.Point==null);
        Verify("R25.a 已取寶仍可搜尋公開地標，未取得線索不索引",
            Landmark(picked,53090,5309001,0).Contains("九棵椰樹") &&
            Landmark(Read([53090,5309001]),53090,5309001,0)=="" &&
            Landmark(treasure,10702,5309001,0)=="");

        var side=Read([53103,5310305,53204,5320402]);
        var related=Guide(side,53103,5310305,0);
        var absent=Guide(Read([53103,5310305]),53103,5310305,0);
        var pursuit=Guide(Read([53103,5310305,53210,5321001]),53103,5310305,0);
        Verify("R24.a RelatedTask 有當局旗標才提供公平的交易或故人的相逢步驟",
            related.Detail.Contains("公平的交易") && related.Action.Contains("麻六甲") &&
            !absent.Action.Contains("水手") && !absent.Detail.Contains("公平的交易") &&
            pursuit.Action.Contains("馬尼拉") && pursuit.Detail.Contains("故人的相逢") &&
            related.Related.SequenceEqual([new StoryNode("任務",53204)]) && absent.Related.Length==0 &&
            pursuit.Related.SequenceEqual([new StoryNode("任務",53210)]));
        Verify("R24.a 提示模式不預告交還鑽石",
            !(related.Action+related.Detail+related.Check+related.Position).Contains("交還鑽石"));
        var pub=Guide(side,53204,5320402,1);
        var inland=Guide(Read([53204,5320403]),53204,5320403,1);
        Verify("R24.b TalkAtPort 麻六甲茶館水手及嘉定驛站分開",
            pub.Action.Contains("麻六甲") && pub.Action.Contains("茶館") && pub.Action.Contains("水手") &&
            inland.Action.Contains("嘉定") && inland.Action.Contains("驛站") && !inland.Action.Contains("水手"));

        var toHavana=new[] {30302,3030201};
        var zero=Guide(Read(toHavana,stock:[new(31002,0)]),30302,3030201,1);
        var one=Guide(Read(toHavana,stock:[new(31002,1)]),30302,3030201,1);
        var unknown=Guide(Read(toHavana),30302,3030201,1);
        var costumeOnly=Read([53103,5310306],stock:[new(34026,1)]);
        var diamond=Guide(costumeOnly,53103,5310306,1);
        Verify("R24.c Delivery 長矛 0／1／缺讀依各自庫存指出行動",
            zero.Action.Contains("缺 1") && zero.Action.Contains("特魯希略") && zero.Position.Contains("補貨港口 特魯希略") &&
            one.Action.Contains("未穿戴") && one.Action.Contains("哈瓦那") && one.Action.Contains("瓦倫蒂娜") &&
            !one.Action.Contains("特魯希略") && one.Detail.Contains("卸下") && one.Detail.Contains("可交付件數未核對") &&
            unknown.Action.Contains("確認") && unknown.Action.Contains("背包") && !unknown.Action.Contains("缺 1") &&
            unknown.Detail.Contains("可交付件數未核對") &&
            diamond.Action.Contains("確認") && diamond.Action.Contains("光明之海") &&
            costumeOnly.QuestReadKeys(new("目標",5310306)).SequenceEqual([new StoryNode("物品",10044)]));
        CheckAlternateIds(root,Verify);
        CheckSavedDelivery(root,Verify);
        VerifySamples(root,Verify);
        if (failures.Count>0) throw new InvalidOperationException(string.Join("；",failures));
    }

    private static void CheckSavedDelivery(string root,Action<string,bool> verify)
    {
        const int spear=31002;
        var file=new SaveFile(File.ReadAllBytes(Path.Combine(root,"PlayerData","0")),0);
        var portable=new SaveFile(file.WithEquipment(spear,1),0);
        var equipment=portable.ReadRoleEquipment();
        var instance=equipment.Single(g=>g.Id==spear && g.Owner==0);
        int slot=Enumerable.Range(0,4).First(i=>!equipment.Any(g=>g.Owner==portable.Hero && g.Slot==i));
        var worn=new SaveFile(portable.WithRoleEquipment(portable.Hero,slot,instance.Guid),0);
        QuestAction Inspect(SaveFile sample)
        {
            var catalog=new WorldCatalog(sample,RoleNames.Hero);
            catalog.Proofs[new("任務",30302)]=new(Active:true);
            catalog.Proofs[new("目標",3030201)]=new(Active:true);
            return Guide(catalog,30302,3030201,1);
        }
        var ready=Inspect(portable);
        var equipped=Inspect(worn);
        verify("R24.c 已存長矛總數相同，未穿戴可交付＆已穿戴先卸下",
            portable.ReadEquipment(spear) is {Quantity:1,Worn:0} &&
            worn.ReadEquipment(spear) is {Quantity:1,Worn:1} &&
            ready.Detail.Contains("未穿戴 1") && ready.Action.Contains("瓦倫蒂娜") &&
            !ready.Detail.Contains("可交付件數未核對") && equipped.Detail.Contains("未穿戴 0") &&
            equipped.Action.Contains("缺 1") && equipped.Action.Contains("先卸下") &&
            !(equipped.Action+equipped.Detail+equipped.Position).Contains("特魯希略"));
    }

    private static void CheckAlternateIds(string root,Action<string,bool> verify)
    {
        var source=DiscoveryCatalog.Current;
        var stories=source.Stories;
        var atlas=source.Atlas;
        var catalog=new WorldCatalog(new SaveFile(File.ReadAllBytes(Path.Combine(root,"PlayerData","0")),0),RoleNames.Hero);
        const int task=990301,goal=9903011,clue=990302,treasure=990303,plot=990304,entry=990305,ending=990306,map=990307;
        const int main=990401,mainBefore=9904011,mainNow=9904012,side=990402,sideNow=9904021,
            terminal=990403,terminalGoal=9904031,unrelated=990404,unrelatedGoal=9904041;
        string condition="QuestTestAlternate";
        StoryNode N(string kind,int id)=>new(kind,id);
        StoryNode T(int id)=>N("任務",id);
        StoryNode G(int id)=>N("目標",id);
        StoryNode D(int id)=>N("對話段",id);
        var addedTasks=new List<int>();
        var addedGoals=new List<int>();
        var addedRules=new List<string>();
        void Rule(StoryNode from,int type,int value)
        {
            string key=condition+addedRules.Count;
            addedRules.Add(key);
            stories.Conditions.Add(key,new(key,[type],[value],[1],[0],null));
            catalog.Graph.Groups(from,[key],stories.Conditions);
        }
        void Task(int id,int type,string name,params int[] steps)
        {
            stories.Tasks.Add(id,new(id,name,"","",type,"",steps,[],null,[],[],[],[],0,null));
            addedTasks.Add(id);
            catalog.Proofs[T(id)]=new(Active:true);
            foreach (int step in steps) catalog.Graph.Link(T(id),G(step),"任務目標");
        }
        void Goal(int id,string label,bool active,int dialog,int port=0,int traceType=0,int[]? trace=null)
        {
            stories.Goals.Add(id,new(id,label,label,1,[],[],0,[],port>0?1:traceType,trace??[port]));
            addedGoals.Add(id);
            catalog.Proofs[G(id)]=new(Active:active);
            Rule(G(id),4,dialog);
        }
        void Accept(int dialog,int accepted)
        {
            var action=new StoryNode("動作",0,condition+accepted);
            catalog.Graph.Link(D(dialog),action,"對話動作");
            catalog.Graph.Link(action,T(accepted),"接受任務");
        }
        var clueKey=new AtlasKey(AtlasKind.Clue,clue);
        var treasureKey=new AtlasKey(AtlasKind.Treasure,treasure);
        var mapKey=new AtlasKey(AtlasKind.Map,map);
        try
        {
            atlas.Entries.Add(clueKey,new(clueKey,"漁夫的圖","QuestTestAlternateClue","寶物線索",
                Target:treasureKey,Detail:"沿南岸航到紅岩岬，在兩塊白石間找寶箱。",ReverseMap:map));
            atlas.Entries.Add(treasureKey,new(treasureKey,"罐子","QuestTestAlternateTreasure","寶物"));
            atlas.Entries.Add(mapKey,new(mapKey,"漁夫的圖","QuestTestAlternateMap","藏寶圖",
                ItemId:map,ClueId:clue,Target:treasureKey));
            atlas.Points.Add(treasureKey,new(1,512,256,516,254));
            Task(task,2,"漁夫的尋寶",goal);
            Goal(goal,"依漁夫的圖尋寶",true,ending,traceType:5,trace:[clue]);
            Accept(entry,task);
            var reward=new StoryNode("獎勵",0,condition+"Reward");
            catalog.Graph.Link(D(entry),reward,"對話獎勵");
            catalog.Graph.Link(reward,N("線索",clue),"獎勵設定");
            var sea=N("海域事件",plot);
            Rule(sea,27,clue);
            var open=new StoryNode("動作",0,condition+"Open");
            catalog.Graph.Link(sea,open,"後續動作");
            catalog.Graph.Link(open,D(plot),"對話");
            var hunt=Guide(catalog,task,goal,2);
            verify("R23.b/c 換編號後依線索與海域事件推導紅岩岬",
                hunt.Action.Contains("紅岩岬") && hunt.Action.Contains("兩塊白石") &&
                hunt.Point==treasureKey && hunt.Check.Contains("海域劇情"));
            atlas.Points.Remove(treasureKey);
            string before=Landmark(catalog,task,goal,0);
            catalog.Progress.Stock.Add(map,new(1,null,false));
            verify("R25.a 完整流程已揭露無座標線索可供地標搜尋",
                Guide(catalog,task,goal,2).Point==null && Landmark(catalog,task,goal,2).Contains("紅岩岬") &&
                before=="" && Guide(catalog,task,goal,0).Point==null && Landmark(catalog,task,goal,0).Contains("紅岩岬"));

            Task(main,1,"海事主線",mainBefore,mainNow);
            Task(side,2,"查訪漁夫",sideNow);
            Task(terminal,2,"回收瓷器",terminalGoal);
            Task(unrelated,2,"查訪漁夫的舊事",unrelatedGoal);
            Goal(mainBefore,"接受調查",false,990405);
            Goal(mainNow,"尋找失落貨物",true,990406);
            // 使用既有酒館話題的完成段與港口。目標和所屬任務都換 ID。
            Goal(sideNow,"進入港口酒館",true,5310702,port:195);
            Goal(terminalGoal,"帶回貨物",true,990406);
            Goal(unrelatedGoal,"與商人交易",true,990407,port:195);
            Accept(990405,side);
            Accept(5310702,terminal);
            catalog.Graph.ConnectTasks(addedTasks.ToDictionary(id=>id,id=>stories.Tasks[id]));
            var linked=Guide(catalog,main,mainNow,0);
            verify("R24.a/b 換編號後依接任務與共同完成段找支線和人物",
                linked.Detail.Contains("查訪漁夫") && linked.Detail.Contains("回收瓷器") &&
                !linked.Detail.Contains("舊事") && linked.Action.Contains("麻六甲的茶館找水手") &&
                !linked.Action.Contains("與商人交易"));
        }
        finally
        {
            foreach (int id in addedTasks) stories.Tasks.Remove(id);
            foreach (int id in addedGoals) stories.Goals.Remove(id);
            foreach (string key in addedRules) stories.Conditions.Remove(key);
            atlas.Points.Remove(treasureKey);
            atlas.Entries.Remove(treasureKey);
            atlas.Entries.Remove(clueKey);
            atlas.Entries.Remove(mapKey);
        }
    }

    private static void VerifySamples(string root,Action<string,bool> verify)
    {
        bool treasure=false,related=false;
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root,"PlayerData")))
        {
            if (!int.TryParse(Path.GetFileName(path),out int slot)) continue;
            var file=new SaveFile(File.ReadAllBytes(path),slot);
            var journal=file.ReadDiscoveryJournal();
            bool Has(int id)=>journal.Any(e=>e.Category=="進行中任務" && e.TaskData?.Goals.Any(g=>g.Id==id &&
                g.Active==true && g.Done!=true)==true);
            bool needPoint=!treasure && Has(5309001) && journal.Any(e=>e.Category=="現有線索" && e.Id==10178);
            bool needRelated=!related && Has(5310305) && Has(5320402);
            if (!needPoint && !needRelated) continue;
            var catalog=new WorldCatalog(file,RoleNames.Hero);
            if (needPoint)
            {
                var guide=Guide(catalog,53090,5309001,0);
                verify($"R23.b/c 隔離樣本槽 {slot} 的現有線索與尋寶座標",
                    guide.Point==new AtlasKey(AtlasKind.Treasure,10178) && guide.Action.Contains("第烏") &&
                    guide.Check.Contains("海域劇情"));
                treasure=true;
            }
            if (needRelated)
            {
                var guide=Guide(catalog,53103,5310305,0);
                verify($"R24.a/b 隔離樣本槽 {slot} 的主支線並行",
                    guide.Detail.Contains("公平的交易") && guide.Action.Contains("麻六甲的茶館找水手"));
                related=true;
            }
        }
        if (!treasure) Console.WriteLine("R23.b/c 隔離樣本沒有符合條件的第烏任務，未執行。");
        if (!related) Console.WriteLine("R24.a/b 隔離樣本沒有同時進行的傷疤與藥草及公平的交易，未執行。");
    }
}
