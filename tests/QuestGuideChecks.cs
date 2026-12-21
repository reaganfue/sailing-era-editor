using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SailingEra;

internal static partial class QuestGuideChecks
{
    internal static void Run(string root)
    {
        NumericEvidence(root);
        DiscoveryEvidence();
        CoinCollection();
        LandEvidence(root);
        var failures=new List<string>();
        void Check(string name,bool ok)
        {
            Console.WriteLine($"R28 {name} {(ok?"通過":"失敗")}");
            if (!ok) failures.Add(name);
        }
        var spear=Live(30302,3030201,[new(31002,0)]);
        string Inspect(WorldCatalog c,int task,int step,int level=2)
        {
            var result=c.GuideStep(new("任務",task),new("目標",step),level);
            return string.Join("\n",new[]{result.Title,result.Action,result.Variable,result.Value,
                result.Requirement,result.Completion}.Concat(result.Details));
        }
        string captain=Inspect(Live(80001,8000101),80001,8000101);
        Check("雙翅與利爪派任可用第二艘僚艦，區分目前派任與任務紀錄",
            captain.Contains("任命納賽爾為僚艦艦長") && captain.Contains("第二艘僚艦") &&
            captain.Contains("卸任") && !captain.Contains("排序規則未核對") && captain.Contains("目前派任未讀"));
        string delivery=Inspect(spear,30302,3030201);
        Check("長矛目前庫存、交付對象、數量及完成依據同時可讀",
            delivery.Contains("特魯希略") && delivery.Contains("瓦倫蒂娜") &&
            delivery.Contains("長矛") && delivery.Contains("背包 0 件") && delivery.Contains("條件第 1 組"));
        string groups=Inspect(Live(53208,5320802),53208,5320802);
        Check("告知總督的各組對話條件與條件方向缺口都有記錄",
            groups.Contains("條件第 1 組") && groups.Contains("條件第 2 組") &&
            groups.Contains("組合") && groups.Contains("對話"));
        string next=Inspect(Live(53204,5320402),53204,5320403,0);
        Check("提示模式遮蔽未啟用步驟",!next.Contains("嘉定") && !next.Contains("拍賣"));
        string mismatched=Inspect(spear,10702,3030201);
        Check("不同任務不借用交付條件",!mismatched.Contains("瓦倫蒂娜") && !mismatched.Contains("長矛"));
        string treasure=Inspect(Live(53090,5309001),53090,5309001,0);
        Check("未讀到線索時提示不顯露海圖地標",!treasure.Contains("椰樹") && !treasure.Contains("第烏"));
        string sea=Inspect(Live(53090,5309001),53090,5309001);
        Check("完整模式讀到藏寶地標和觸發情境",sea.Contains("第烏") && sea.Contains("椰樹") && sea.Contains("海域劇情"));
        string talk=Inspect(Live(53204,5320402),53204,5320402);
        Check("完整模式列出麻六甲的人物、對話來源及開放條件",
            talk.Contains("麻六甲") && talk.Contains("茶館") && talk.Contains("水手") &&
            talk.Contains("話題地點") && talk.Contains("話題開放"));

        var raw=SourceRows();
        var coverage=spear.QuestGuideCoverage;
        Check("原表每筆主、額外目標引用與覆蓋分母獨立比對",
            coverage.Available && coverage.QuestRows==raw.Tasks && coverage.ObjectiveRows==raw.Objectives &&
            coverage.MatchedObjectiveRows==raw.Matched && coverage.UnmatchedObjectiveRows==raw.Objectives-raw.Matched &&
            coverage.MissingObjectiveReferences==raw.Missing &&
            coverage.ValidObjectiveRows+coverage.PartialObjectiveRows+coverage.UninterpretedObjectiveRows==raw.Matched &&
            coverage.ValidObjectiveRows>0 && coverage.PartialObjectiveRows>0 &&
            ReferenceEquals(coverage,Live(53204,5320402).QuestGuideCoverage));
        var stories=DiscoveryCatalog.Current.Stories;
        Check("R31.a 懸賞回報區分任務 #910101 與原始模式碼 4",
            Inspect(Live(910101,911101),910101,911101).Contains("回報「捉拿流亡船隊」") &&
            Inspect(Live(910101,911101),910101,911101).Contains("提交模式 4"));
        Check("R31.a 艙室職務和人物由各欄位交叉核對",
            Live(54201,5420101).GuideStep(new("任務",54201),new("目標",5420101),2)
                .Requirement.Contains("任命沈仕為測量員"));
        string port=Inspect(Live(51101,5110105),51101,5110105);
        Check("R31.b 顯示購買數量與零值方向缺口，保留原始回傳索引",
            port.Contains("購買紅松木") && port.Contains("2 件") && port.Contains("零值含意未核對") &&
            port.Contains("回傳索引 3"));
        string crew=Inspect(Live(10752,1075201),10752,1075201);
        Check("R31.b 原文目標等級與資料表原值分開",
            crew.Contains("原文要求達到 6 級") && crew.Contains("門檻原值 5") &&
            crew.Contains("比較方式未核對"));
        bool exact=raw.Partial.All((row)=>
        {
            var guide=spear.GuideStep(new("任務",row.Owner),new("目標",row.Id),2);
            if (guide.ConditionGroups.Length!=row.Conditions.Length) return false;
            foreach (var (expected,actual) in row.Conditions.Zip(guide.ConditionGroups))
            {
                if (expected.Ordinal!=actual.Ordinal || expected.Key!=actual.Key || actual.Source is not { } source ||
                    !source.Types.SequenceEqual(expected.Types) || !source.Param.SequenceEqual(expected.Parameters) ||
                    !source.Amount.SequenceEqual(expected.Amounts) || !source.Param2.SequenceEqual(expected.SecondParameters) ||
                    source.Result!=expected.Result || actual.Terms.Length!=expected.Types.Length) return false;
                for (int i=0;i<actual.Terms.Length;i++)
                {
                    var term=actual.Terms[i];
                    long second=expected.SecondParameters[expected.SecondParameters.Length==1?0:i];
                    string tag=$"條件第 {actual.Ordinal} 組 · 第 {i+1} 項";
                    if ((term.Type,term.Parameter,term.Amount,term.SecondParameter)!=
                        (expected.Types[i],expected.Parameters[i],expected.Amounts[i],second) ||
                        !guide.Requirement.Contains($"{tag}　{term.Text}") ||
                        !guide.Details.Any(s=>s.Contains($"{tag} · ") &&
                            s.Contains($"（類型 {term.Type}） · 參數 {term.Parameter}／數值 {term.Amount}／第二參數 {second}")))
                        return false;
                }
            }
            return true;
        });
        Check("R31.a 原表 331 目標／346 組／589 項，按順序比對原始類型、三欄與回傳索引",
            exact && raw.Partial.Length==331 && coverage.ReviewedPartialObjectiveRows==331 &&
            coverage.PartialConditionGroups==346 && coverage.PartialConditionRows==589 &&
            coverage.PartialObjectiveRows==331);
        Check("R40.a 原表逐筆標記操作證據，與玩家當前完成狀態分開",
            raw.Partial.All(row=>
            {
                var guide=spear.GuideStep(new("任務",row.Owner),new("目標",row.Id),2);
                string expected=row.Id is 8000101 or 8200101?"原版實測已推進":"原版觸發待實測";
                return guide.Requirement.Contains(expected) && !guide.Value.Contains("實測");
            }) && !Inspect(Live(80001,8000101),80001,8000101,0).Contains("原版實測") &&
            !mismatched.Contains("觸發待實測") &&
            !Inspect(Live(53204,5320402),53204,5320402,1).Contains("觸發待實測"));
        string shen=Inspect(Live(82001,8200101),82001,8200101);
        var shenTask=stories.Tasks[82001];
        var shenGoal=stories.Goals[8200101];
        var shenGroup=stories.Conditions[shenGoal.Conditions.Single()];
        var observed=WorldCatalog.ObservedCaptain;
        Check("R40.b 不沿用同號委託、錯任務、重複條件或不同參數",
            observed(shenTask,shenGoal,shenGroup) &&
            !observed(shenTask with {Dynamic=true},shenGoal,shenGroup) &&
            !observed(shenTask with {Id=80001},shenGoal,shenGroup) &&
            !observed(shenTask,shenGoal with {Conditions=[shenGroup.Key,shenGroup.Key]},shenGroup) &&
            !observed(shenTask,shenGoal with {Conditions=["different"]},shenGroup with {Key="different"}) &&
            new[]{shenGroup with {Types=[111]},shenGroup with {Param=[2]},shenGroup with {Amount=[131]},
                shenGroup with {Param2=[1]},shenGroup with {Result=1},shenGroup with {Types=[112,112]}}
                .All(changed=>!observed(shenTask,shenGoal,changed)));
        Check("R40.b 沈仕在第四艘僚艦推進，和納賽爾實測位置分開",
            shen.Contains("任命沈仕為僚艦艦長") && shen.Contains("第四艘僚艦") &&
            shen.Contains("卸任") && shen.Contains("任命船長") && !shen.Contains("排序規則未核對") &&
            !shen.Contains("第二艘僚艦") && !captain.Contains("第四艘僚艦") &&
            Inspect(Live(81001,8100101),81001,8100101).Contains("排序規則未核對"));
        Check("R36、R40 實測只計入納賽爾與沈仕的指定目標，不把同類角色併入",
            coverage.UnconfirmedPartialObjectiveRows==329 &&
            coverage.Details.Any(d=>d.Contains("實測推進 2 筆") && d.Contains("待實測 329 筆")) &&
            Inspect(Live(83001,8300101),83001,8300101).Contains("排序規則未核對") &&
            !Inspect(Live(83001,8300101),83001,8300101).Contains("第二艘僚艦"));
        var preview=Live(53204,5320402).GuideStep(new("任務",53204),new("目標",5320403),1);
        Check("R31.b 低劇透的未啟用步驟不交出原始條件或詳細文字",
            preview.Title=="未公開步驟" && preview.ConditionGroups.Length==0 && preview.Details.Length==0 &&
            preview.Action=="" && preview.Requirement=="");
        const int cargoTask=55501,cargoGoal=5550105,item=21311;
        string unknownStock=Inspect(Live(cargoTask,cargoGoal),cargoTask,cargoGoal);
        string emptyStock=Inspect(Live(cargoTask,cargoGoal,cargo:[new(item,0)]),cargoTask,cargoGoal);
        Check("R31.b 未讀船艙與已讀零件分列，均保留比較方式未核對",
            unknownStock.Contains("目前船艙 未讀") && !unknownStock.Contains("目前船艙 0 件") &&
            emptyStock.Contains("目前船艙 0 件") && emptyStock.Contains("比較方式未核對"));
        var capacity=Live(54101,5410109).GuideStep(new("任務",54101),new("目標",5410109),2);
        Check("R31.b 缺即時金幣與艦隊讀值時，仍分列目標金額和船數",
            capacity.Requirement.Contains("金幣金額 30,000") && capacity.Requirement.Contains("目前金幣 未讀") &&
            capacity.Requirement.Contains("艦隊船數 5 艘") && capacity.Requirement.Contains("現役艦隊 未讀"));
        Check("R36 從攻略入口保留金幣與船數原值，未讀不推定結算",
            capacity.ConditionGroups is [{Terms:[{Type:30,Parameter:30000,Amount:1},{Type:50,Parameter:5,Amount:0}]}] &&
            capacity.Requirement.Contains("回任務簿核對是否結算") && !capacity.Requirement.Contains("還差") &&
            capacity.Value.Contains("目前啟用"));
        var ports=Live(52104,5210405).GuideStep(new("任務",52104),new("目標",5210405),2);
        Check("R31.a 美洲西岸六處港口圖鑑條件從第二參數各自配對",
            new[]{"利馬","蘭巴耶克","通貝斯","巴拿馬","瓜地馬拉","阿卡普科"}
                .All(name=>ports.Requirement.Contains($"把{name}登錄到港口圖鑑")) &&
            ports.Requirement.Contains("組合（同時或擇一）") &&
            ports.ConditionGroups.Single().Terms.Count(term=>term.Type==61)==6);
        var council=Live(55103,5510301).GuideStep(new("任務",55103),new("目標",5510301),2);
        Check("R31.a 議會參照與大開曼同號，缺欄位歸屬證據時不指路",
            council.Requirement.Contains("到議事廳") && council.Requirement.Contains("歸屬未核對") &&
            !council.Requirement.Contains("大開曼") && council.Details.Any(s=>s.Contains("參數 231／數值 1")));
        var publicDuty=Live(54201,5420101).GuideStep(new("任務",54201),new("目標",5420101),0);
        Check("R31.b 提示層也從數值欄讀派任人物，隱藏原始條件鍵",
            publicDuty.Requirement.Contains("沈仕") && publicDuty.Requirement.Contains("測量員") &&
            publicDuty.ConditionGroups.Length==0 && !publicDuty.Requirement.Contains("TaskObjective_Condition"));
        Check("原表已配對的每一目標都能在完整模式生成內容",stories.Tasks.Values.All(task=>task.GoalIds.All(id=>
        {
            var step=spear.GuideStep(StoryNode.Task(task),StoryNode.Goal(false,id),2);
            return step.Title.Length>0 && step.Requirement.Length>0 &&
                (stories.Goals.ContainsKey(id)?step.Variable.Contains("目標 #"+id):step.Title=="目標待核對");
        })));

        var path=Path.Combine(root,"PlayerData","5");
        if (File.Exists(path))
        {
            var file=new SaveFile(File.ReadAllBytes(path),5);
            var saved=new WorldCatalog(file,RoleNames.Hero);
            if (file.Hero==154 && file.Coins==238113)
            {
                var contribution=saved.GuideStep(new("任務",13101),new("目標",1310101),2);
                var ships=saved.GuideStep(new("任務",54101),new("目標",5410109),2);
                Check("R36 隔離第 5 槽攻略分列現值與任務本身的結算紀錄",
                    contribution.ConditionGroups is [{Terms:[{Type:29,Parameter:183,Amount:300,SecondParameter:1}]}] &&
                    contribution.Requirement.Contains("本槽港口貢獻 0") && contribution.Requirement.Contains("還差 300") &&
                    contribution.Value.Contains("目前啟用") && ships.Requirement.Contains("本槽現役艦隊 5 艘") &&
                    ships.Requirement.Contains("等於設定值") && ships.Value.Contains("已記錄完成"));
            }
            var local=saved.LocalQuestGuideCoverage;
            var task=new StoryNode("委託",54301);
            var goal=new StoryNode("委託目標",543011);
            var guide=saved.GuideStep(task,goal,2);
            Check("隔離第 5 槽的委託，解析 10 件貨品及受理港，單獨統計",
                local.Available && local.QuestRows==2 && local.ObjectiveRows==4 &&
                guide.Requirement.Contains("交付 10 件") && guide.Details.Any(x=>x.Contains("委託設定港口")) &&
                !guide.Title.Contains("item%") && !guide.Title.Contains("amount%") &&
                saved.GuideStep(new("任務",task.Id),goal,2).Title=="目標待核對");

            saved.Proofs[task]=new(Active:true,Done:false);
            saved.Proofs[goal]=new(Active:true,Done:false);
            Check("本槽委託交付啟用後，準備指引也採用原物品和數量",
                saved.QuestPreparation(task,goal,2) is {Item:"青瓷",Need:10});
            var duplicate=stories.Tasks[30302];
            var commission=saved.Local!;
            string sameKey=stories.Goals[3030201].Conditions.Single();
            commission.Tasks[duplicate.Id]=duplicate with { Dynamic=true,Objectives=[],Extra=[3030201] };
            commission.Goals[3030201]=stories.Goals[3030201] with
            {
                Name="委託額外目標對照",Detail="到受理處確認追加目標。",Conditions=[sameKey],Items=[]
            };
            commission.Conditions[sameKey]=new(sameKey,[128],[21311],[7],[0],null);
            var extra=saved.GuideStep(new("委託",30302),new("委託目標",3030201),2);
            var fixedStep=saved.GuideStep(new("任務",30302),new("目標",3030201),2);
            Check("同號的固定主任務與委託額外目標保有各自條件",
                extra.Variable.Contains("額外目標") && extra.Title=="委託額外目標對照" &&
                !extra.Requirement.Contains("長矛") && fixedStep.Requirement.Contains("長矛"));
            Check("R31.a 同名條件鍵、同任務 ID 和同目標 ID 維持各自原值",
                extra.ConditionGroups is [{ Terms:[{Type:128,Parameter:21311,Amount:7}]}] &&
                fixedStep.ConditionGroups is [{ Terms:[{Type:4}]}] &&
                extra.Details.Any(d=>d.Contains($"本槽委託條件表 · {sameKey}")) &&
                fixedStep.Details.Any(d=>d.Contains($"同版條件表 · {sameKey}")));
        }
        else Console.WriteLine("R28 隔離第 5 槽委託未執行，缺少指定副本。");
        if (failures.Count>0) throw new InvalidOperationException(string.Join("；",failures));
    }

    private static void LandEvidence(string root)
    {
        var saved=new WorldCatalog(new SaveFile(File.ReadAllBytes(Path.Combine(root,"PlayerData","7")),7),RoleNames.Hero);
        var stored=saved.GuideStep(new("任務",14402),new("目標",1440201),2);
        var live=Live(14202,1420201).GuideStep(new("任務",14202),new("目標",1420201),2);
        if (!stored.Requirement.Contains("同號事件 #1015") || !stored.Requirement.Contains("地圖 #110") ||
            stored.Requirement.Contains("地圖 #198") || !stored.Value.Contains("目前啟用") ||
            !live.Requirement.Contains("陸地完成事件紀錄未讀") || live.Requirement.Contains("地圖 #110"))
            throw new InvalidOperationException("R36 陸地完成事件未接到攻略或誤用了同號主目標。");
        Console.WriteLine("R36 存檔陸地同號事件、任務啟用與當局未讀分開。");
    }

    private static void CoinCollection()
    {
        QuestGuide Inspect(int task,int level,params StoryStock[] items)=>Live(task,task*100+1,items)
            .GuideStep(new("任務",task),new("目標",task*100+1),level);
        foreach (int task in new[]{14102,14202,14302,14402,14502})
        {
            var one=Inspect(task,2,new(10114,4),new(10115,0),new(10116,0),new(10117,0));
            if (!one.Value.Contains("凱撒金幣 1/4") || !one.Action.Contains("還缺 3 種") ||
                !one.Action.Contains("背包還缺 3 種") || !one.Action.Contains("取得紀錄") ||
                !one.Action.Contains("任務簿") || one.Action.Contains("逐一尋找") ||
                !one.Action.Contains("凱撒金幣下落") || !one.Requirement.Contains("#10115") ||
                !one.Requirement.Contains("#10116") || !one.Requirement.Contains("#10117") ||
                !one.Value.Contains("目前啟用") || !one.Requirement.Contains("#1015"))
                throw new InvalidOperationException($"R36 #{task} 四種金幣與陸地事件未分開，或重複同種被誤計。{one.Value} {one.Action}");
        }
        var missing=Inspect(14202,2,new(10114,1),new(10115,0));
        var all=Inspect(14202,2,new(10114,1),new(10115,1),new(10116,1),new(10117,1));
        var hint=Inspect(14202,0,new(10114,1),new(10115,0),new(10116,0),new(10117,0));
        if (!missing.Value.Contains("未讀 2 種") || missing.Action.Contains("還缺 3 種") ||
            !all.Value.Contains("凱撒金幣 4/4") || !all.Value.Contains("目前啟用") ||
            !all.Action.Contains("任務簿") || all.Action.Contains("還缺") || hint.Requirement.Contains("#10115"))
            throw new InvalidOperationException("R36 凱撒金幣缺讀、集齊仍未結算或提示層的邊界錯誤");
        Console.WriteLine("R36 五條凱撒金幣任務分列種類、未讀、缺額及任務狀態。");
    }

    internal static void NumericEvidence(string root)
    {
        var failures=new List<string>();
        void Check(string label,bool ok)
        {
            if (!ok) failures.Add(label);
            Console.WriteLine($"R36 {label} {(ok?"通過":"失敗")}");
        }
        string Coins(long? value)=>WorldCatalog.QuestNumericCondition("核對金幣金額 30,000","目前金幣",30000,value,"");
        string Count(long? value)=>WorldCatalog.QuestNumericCondition("核對艦隊船數 5 艘","本槽現役艦隊",5,value," 艘");
        string Contribution(long? value)=>WorldCatalog.QuestNumericCondition("將卡利卡特貢獻值提升至 300","本槽港口貢獻",300,value,"");
        string highCoins=Coins(495464927), twoShips=Count(2), fiveShips=Count(5);
        string atZero=Contribution(0), nearThreshold=Contribution(299), threshold=Contribution(300);
        Check("#5410109 金幣高於表值與船數還缺 3 艘分列",
            highCoins.Contains("目前金幣 495,464,927") && highCoins.Contains("高於設定值") &&
            twoShips.Contains("本槽現役艦隊 2 艘") && twoShips.Contains("還差 3 艘") &&
            twoShips.Contains("比較方式未核對") && fiveShips.Contains("等於設定值"));
        Check("#1310101 貢獻明零、門檻兩側及未讀有各自證據",
            atZero.Contains("本槽港口貢獻 0") && atZero.Contains("還差 300") &&
            nearThreshold.Contains("還差 1") && threshold.Contains("等於設定值") &&
            Contribution(1000).Contains("高於設定值") && Contribution(null).Contains("本槽港口貢獻 未讀") &&
            !Contribution(null).Contains("還差"));
        var prior=Path.Combine(root,"PlayerData","3");
        if (File.Exists(prior))
        {
            var source=new SaveFile(File.ReadAllBytes(prior),3);
            if (source.Hero==154 && source.Coins==495464927)
                Check("隔離第 3 槽從原檔分別讀出金額及現役艦隊的差額",
                    Coins(source.Coins).Contains("高於設定值") && Count(source.ReadFleet().Length).Contains("還差 3 艘"));
        }
        if (failures.Count>0) throw new InvalidOperationException(string.Join("；",failures));
    }

    internal static void DiscoveryEvidence()
    {
        string Status(bool unread,string? state)=>WorldCatalog.QuestDiscoveryCondition("獨眼惡魔之角",0,unread,state);
        string found=Status(false,"新發現"), missing=Status(false,null), unread=Status(true,"已報告");
        if (!found.Contains("已登錄（新發現）") || !found.Contains("回任務簿核對") ||
            !missing.Contains("未列於本槽發現物紀錄") || !unread.Contains("發現物紀錄未讀") || unread.Contains("已報告") ||
            !found.Contains("零值含意未核對"))
            throw new InvalidOperationException("R36 #6410004 已登錄、未見與未讀分列，發現狀態與任務結算分開");
        Console.WriteLine("R36 #6410004 已登錄、未見與未讀分列，發現狀態與任務結算分開 通過");
    }

    private sealed record SourceCondition(int Ordinal,string Key,int[] Types,long[] Parameters,
        long[] Amounts,long[] SecondParameters,int? Result);
    private sealed record SourceGoal(int Owner,int Id,SourceCondition[] Conditions);

    private static (int Tasks,int Objectives,int Matched,int Missing,SourceGoal[] Partial) SourceRows()
    {
        byte[] bytes=ShipImages.ReadTextAssets();
        int Read(int index)=>BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(index,4));
        long Long(int index)=>BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(index,8));
        int Short(int index)=>BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(index,2));
        int Field(int row,int index)
        {
            int table=row-Read(row),offset=4+2*index;
            int relative=offset<Short(table)?Short(table+offset):0;
            return relative==0?0:row+relative;
        }
        IEnumerable<int> Vector(int entry,int stride=4)
        {
            if (entry==0) yield break;
            int start=entry+Read(entry);
            for (int i=0;i<Read(start);i++) yield return start+4+stride*i;
        }
        string String(int entry)
        {
            if (entry==0) return "";
            int start=entry+Read(entry);
            return Encoding.UTF8.GetString(bytes,start+4,Read(start));
        }
        int[] Rows(int pointer)=>Vector(Field(pointer+Read(pointer),0)).Select(at=>at+Read(at)).ToArray();
        int[] tasks=Rows(24947312),objectives=Rows(25035560);
        var goals=objectives.ToDictionary(at=>Read(Field(at,0)));
        var links=tasks.SelectMany(at=>Vector(Field(at,5)).Concat(Vector(Field(at,6)))
            .Select(Read).Where(id=>id!=0).Select(id=>(Owner:Read(Field(at,0)),Goal:id))).ToArray();
        var definitions=Rows(633136).ToDictionary(at=>String(Field(at,0)));
        SourceCondition Condition(string key,int ordinal)
        {
            int def=definitions[key], result=Field(def,6);
            long[] Longs(int column)=>Vector(Field(def,column),8).Select(Long).ToArray();
            return new(ordinal,key,Vector(Field(def,2)).Select(Read).ToArray(),Longs(3),Longs(4),Longs(5),
                result==0?null:Read(result));
        }
        var matched=links.Where(row=>goals.ContainsKey(row.Goal)).DistinctBy(row=>row.Goal).ToArray();
        var partial=new List<SourceGoal>();
        foreach (var (owner,id) in matched)
        {
            var groups=Vector(Field(goals[id],4)).Select((at,index)=>(Key:String(at),Ordinal:index+1))
                .Where(key=>key.Key is not ("" or "0")).Select(key=>Condition(key.Key,key.Ordinal)).ToArray();
            if (groups is [{Types:[var type],Parameters:[var p],Amounts:[var n],SecondParameters:[var q]}] &&
                q==0 && (type==0?p==0 && n==0:type is 2 or 4 or 8 or 9 or 27 or 33 && p>0 && n==1)) continue;
            partial.Add(new(owner,id,groups));
        }
        return (tasks.Length,objectives.Length,matched.Length,links.Count(row=>!goals.ContainsKey(row.Goal)),partial.ToArray());
    }

    private static WorldCatalog Live(int task,int goal,StoryStock[]? items=null,StoryStock[]? cargo=null)
    {
        int group=DiscoveryCatalog.Current.Stories.Goals[goal].Group;
        return new(new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,null,0,null,null,null,
            [new(task,group,null,[new(goal,group,0,false,true)],[])],[],items??[],[],[],Cargo:cargo));
    }
}
