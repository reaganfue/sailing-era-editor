using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static async Task QuestGifts(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        await w.Window.ScanAsync(root,4);
        await w.Idle();
        w.Click("世界狀態與攻略");
        w.Mode.SelectedIndex=2;
        w.Search.Text="#50101";
        w.List.SelectedIndex=0;
        w.Click("查看進度與流程");
        await w.Idle();
        string[] names=["高級望遠鏡","月桂花冠","環形胸針","黃金小秤"];
        string[] positions=["E6,N0","E43,N0","W80,N0","W49,N0"];
        static bool LoadEvidence(string text)=>text.Contains("原版讀檔對照") &&
            text.Contains("單件只完成對應一步") && text.Contains("四件齊備時任務完成") &&
            text.Contains("僅有取得紀錄時四步都未完成") && text.Contains("自然取得的原版觸發待實測");
        string text=w.Text();
        Expect(names.All(name=>text.Contains($"{name}　背包 0 件　進行中")),
            "R45.b 已存步驟沒有並列四件禮物的庫存與任務紀錄");
        for (int i=0;i<4;i++)
        {
            w.Click($"查看節點 {5010101+i}");
            await w.Idle();
            var selected=w.Field<Border>($"選取步驟 {5010101+i}");
            string step=string.Join("\n",WorldChecks.Find<TextBlock>(selected).Select(t=>t.Text));
            Expect(step.Contains($"到 {positions[i]} 附近搜尋「{names[i]}」") &&
                step.Contains($"破舊的木箱 #{10181+i}　設定位置 {positions[i]}") &&
                step.Contains("原版觸發待實測"),"R45.c 同名箱與物品、座標或驗證狀態錯配 "+names[i]);
            Expect(LoadEvidence(step),"R45.d 已存步驟缺讀檔對照或混淆自然觸發 "+names[i]);
        }
        w.Click("清單");
        Expect(w.Text().Contains("黃金小秤　背包 0 件　進行中"),"R45.b 清單遺失禮物盤點");
        Expect(LoadEvidence(w.Text()),"R45.d 清單缺讀檔對照");
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("原版讀檔對照"),"R45.d 提示模式透露結算對照");
        Expect(!w.Text().Contains("四份禮物") && !positions.Any(p=>w.Text().Contains(p)),
            "R45.c 提示層洩露木箱位置");
        Console.WriteLine("R45.b/c 已存四件禮物、同名獎勵箱、赤道座標、切換清單及降級通過");
        w.Click("遊戲當局");
        var session=Guid.NewGuid();
        int sequence=0,count=0;
        bool requested=false;
        int[] items=[33012,33006,33044,34030];
        w.Window.ReadGuideFrame=(query,token)=>
        {
            requested=items.All(query.Items.Contains);
            var goals=Enumerable.Range(1,4).Select(i=>new StoryObjective(5010100+i,1,0,i==1,i!=1)).ToArray();
            return Task.FromResult<StoryFrame?>(new StoryFrame(Game.Supported,session,++sequence,153,5,0,126,
                null,null,50101,[new(50101,1,null,goals,[])],[],
                requested?[new(33012,0),new(33006,1),new(34030,count)]:[],[],[]));
        };
        async Task Next()
        {
            int previous=sequence;
            using var limit=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
            while(sequence==previous) await Task.Delay(40,limit.Token);
            await w.Idle();
        }
        w.Click("跟隨遊戲進度");
        await w.Idle();
        w.Mode.SelectedIndex=2;
        w.Click("跟隨遊戲追蹤");
        await Next();
        text=w.Text();
        Expect(requested && text.Contains("高級望遠鏡　背包 0 件　已完成") &&
            text.Contains("當局未讀取委託定義") &&
            text.Contains("月桂花冠　背包 1 件　進行中") && text.Contains("環形胸針　背包未讀　進行中") &&
            text.Contains("背包已有「月桂花冠」") && !text.Contains("按赤道附近的設定位置找木箱") &&
            text.Contains("黃金小秤　背包 0 件　進行中") && Marked(w).Length==3,
            "R45.b 當局缺讀、零、已有未結算與完成後移出混淆");
        Expect(LoadEvidence(text),"R45.d 當局缺讀檔對照");
        count=2;
        Program.Capture(w.Window,Path.Combine(work,"gifts.png"));
        await Next();
        Expect(w.Text().Contains("黃金小秤　背包 2 件　進行中") && w.Field<Border>("選取步驟 5010102")!=null,
            "R45.b 非選中物品數量更新後盤點未刷新或改選");
        session=Guid.NewGuid();
        sequence=0;
        await Next();
        Expect(w.Text().Contains("當局同步中") && !w.Text().Contains("黃金小秤　背包 2 件"),
            "R45.b 換局未重新同步或殘留舊盤點");
        w.Click("暫停同步");
        var mission=new StoryMission(50101,1,null,Enumerable.Range(5010101,4)
            .Select(id=>new StoryObjective(id,1,0,false,true)).ToArray(),[]);
        foreach(var input in new[]{mission with {Objectives=mission.Objectives![..1]},
            mission with {Group=2},mission with {Extra=null},mission with {Objectives=[..mission.Objectives![..3],mission.Objectives[0]]}})
        {
            var frame=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,0,126,null,null,50101,[input],[],[],[],[]);
            var catalog=new WorldCatalog(frame);
            var guide=catalog.GuideStep(new("任務",50101),new("目標",5010101),2);
            Expect(guide.Gifts.Length==0 && !guide.Action.Contains("E6,N0"),
                "R45.b/c 當局只有部分同號目標、組別不符或歸屬缺讀仍顯示四件定位");
            Expect(!guide.Requirement.Contains("原版讀檔對照"),"R45.d 當局四步配對不完整仍套用結算對照");
        }
        Console.WriteLine("R45.b、R45.d 當局模擬四項查詢、缺讀、更新、換局與讀檔對照範圍通過");
    }

    internal static async Task QuestPreviewStock(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Click("遊戲當局");
        var session=Guid.NewGuid();
        int sequence=0,amount=0;
        bool wanted=false;
        w.Window.ReadGuideFrame=(query,token)=>
        {
            wanted=query.Items.Contains(21311);
            return Task.FromResult<StoryFrame?>(new StoryFrame(Game.Supported,session,++sequence,155,3,0,119,
                null,null,55501,[new(55501,1,null,[new(5550101,1,0,false,true)],[])],[],[],[],[],
                wanted?[new(21311,amount)]:[]));
        };
        async Task Next()
        {
            int previous=sequence;
            using var limit=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
            while(sequence==previous) await Task.Delay(40,limit.Token);
            await w.Idle();
        }
        w.Click("跟隨遊戲進度");
        await w.Idle();
        w.Mode.SelectedIndex=2;
        w.Click("跟隨遊戲追蹤");
        w.Click("查看節點 5550105");
        await Next();
        Expect(wanted && w.Text().Contains("目前船艙 0 件"),"R31.b 預覽琴酒未要求船艙讀值或明示零未送達");
        amount=2;
        await Next();
        Expect(w.Text().Contains("目前船艙 2 件") && w.Field<Border>("選取步驟 5550105")!=null,
            "R31.b 單獨貨艙更新時預覽仍顯示舊數量");
        w.Mode.SelectedIndex=0;
        await Next();
        Expect(!wanted && !w.Text().Contains("目前船艙 2 件"),"R31.b 降劇透仍查未啟用步驟");
        w.Click("暫停同步");
        Console.WriteLine("R31.b 當局預覽要求指定貨品，0 → 2 隨船艙更新，降劇透撤去預覽。");
    }

    internal static async Task QuestCoinStock(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Click("遊戲當局");
        var session=Guid.NewGuid();
        int sequence=0,extra=0;
        bool wanted=false;
        w.Window.ReadGuideFrame=(query,token)=>
        {
            wanted=Enumerable.Range(10114,4).All(id=>query.Items.Contains(id));
            return Task.FromResult<StoryFrame?>(new StoryFrame(Game.Supported,session,++sequence,153,5,0,126,
                null,null,14202,[new(14202,1,null,[new(1420201,1,0,false,true)],[])],[],
                wanted?[new(10114,1),new(10115,extra),new(10116,0),new(10117,0)]:[],[],[]));
        };
        async Task Next()
        {
            int previous=sequence;
            using var limit=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
            while(sequence==previous) await Task.Delay(40,limit.Token);
            await w.Idle();
        }
        w.Click("跟隨遊戲進度");
        await w.Idle();
        w.Mode.SelectedIndex=2;
        w.Click("跟隨遊戲追蹤");
        await Next();
        Expect(wanted && w.Text().Contains("背包凱撒金幣 1/4") && w.Text().Contains("背包還缺 3 種"),
            "R36 同名金幣未完整查詢四種，或攻略缺少盤點和下一步");
        Program.Capture(w.Window,Path.Combine(work,"coins.png"));
        extra=2;
        await Next();
        Expect(w.Text().Contains("背包凱撒金幣 2/4") && w.Text().Contains("背包還缺 2 種"),
            "R36 新增兩枚同種金幣後應只多一種");
        w.Click("暫停同步");
        Console.WriteLine("R36 即時追蹤四個不同物品，持有種類 1 → 2 通過。");
    }

    internal static async Task TreasureInstances(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Window.Width=1330;
        w.Window.Height=1000;
        w.Window.SlotChoice.SelectedItem=w.Window.SlotChoice.Items.Cast<object>().Single(r=>r.ToString()!.Contains("存檔 7"));
        await w.Idle();
        Expect(w.Window.SelectedSlot==7,"R33.c 未切至第七槽");
        w.Click("大地圖與尋寶");
        w.Mode.SelectedIndex=2;
        w.Field<ComboBox>("尋寶類別").SelectedItem="生成與掉落";
        var kind=w.Field<ComboBox>("細分類別");
        var state=w.Field<ComboBox>("取得狀態");
        kind.SelectedItem="漂流戰利品";
        w.List.SelectedIndex=0;
        Expect(w.List.Items.Count==3 && w.Text().Contains("建立後 2 日"),"R33.a 未分列三包及建立日差");
        w.List.SelectedIndex=1;
        Expect(w.Text().Contains("E129,N32 同整度共 2 包") && w.Text().Contains("AI 生成未確認"),
            "R46 漂流戰利品缺少同整度包數或生成界線");
        Expect(w.Text().Contains("存檔旗艦的西北方") && w.Text().Contains("眼罩 × 1") &&
            w.Text().Contains("搜刮") && w.Text().Contains("本次拾取未核對"),"R37.a 找不到西北方的眼罩");
        Expect(w.Text().Contains("眼罩 × 1（本槽背包 0）") && w.Text().Contains("天鵝絨 × 3（本槽船艙 3）") &&
            w.Text().Contains("包內剩餘") && w.Text().Contains("部分拾取"),
            "R41 眼罩與天鵝絨應分清包內剩餘和本槽持有，持有同種貨物不能當成拾取");
        w.List.SelectedIndex=2;
        Expect(!w.Text().Contains("天鵝絨 × 3") && w.Text().Contains("棉服 × 1（本槽背包 0）"),
            "R41 同座標換包必須更換持有物品對照");
        Expect(w.Text().Contains("存檔旗艦的東南方") && w.Text().Contains("棉服 × 1") &&
            w.Text().Contains("逐件拾取") && w.Text().Contains("刷新間隔未核對"),"R37.a 同座標換包未更新");
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"seaLoot.png"));
        kind.SelectedItem="海上漂浮物";
        w.Search.Text="#10101";
        Expect(w.Text().Contains("東亞西部") && w.Text().Contains("水糧"),"R33.a 漂浮補給海域區段缺名");
        w.Search.Text="#10109";
        Expect(w.Text().Contains("本槽生成名單 未列入") && w.Text().Contains("內容鍵 有紀錄") &&
            w.Text().Contains("拾取名單 未列入") && w.Text().Contains("本次拾取未核對"),
            "R33.c 缺本槽生成與拾取紀錄，或把物資內容當作本次生成");
        w.Search.Text="#10110";
        Expect(w.Text().Contains("本槽生成名單 有紀錄") && w.Text().Contains("拾取名單 未列入"),
            "R33.c 舊的生成名單狀態殘留");
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"floating.png"));
        w.Search.Clear();
        kind.SelectedItem="航行事件";
        w.Search.Text="#8";
        Expect(w.Text().Contains("列入每日事件檢查設定") && w.Text().Contains("刷新間隔未核對"),
            "R33.a 日檢誤報刷新");
        w.Search.Clear();
        kind.SelectedItem="陸地事件";
        w.Search.Text="彩虹寶藏";
        Expect(w.List.Items.Count==1 && w.Text().Contains("地圖 #129") && w.Text().Contains("種子 #1290101")
            && w.Text().Contains("地圖 #129　本槽已列入完成事件") && w.Text().Contains("刷新週期未核對"),
            "R33.b 地圖、種子、事件紀錄或未確認週期未送到畫面");
        Expect(w.Text().Contains("4 欄都引用 #12901") && w.Text().Contains("同池 10 筆正權重事件") &&
            w.Text().Contains("先看問號的事件名稱") && w.Text().Contains("本次取得未核對"),
            "R42 玩家無法區分問號、事件池配置與實際取得");
        state.SelectedItem="已取得";
        Expect(w.List.Items.Count==0,"R33.c 把完成陸地事件當成領取寶物");
        state.SelectedItem="未核對";
        Expect(w.List.Items.Count==1,"R33.c 無寶物取得依據的事件應留在未核對");
        string shown=w.Text();
        Expect(shown.Contains("高山問號「林中小屋」") && shown.Contains("不同事件池"),
            "R47.b 里斯本實測地形與同池事件未分開");
        Expect(shown.Contains("彩虹寶藏 #21101　已列入") && shown.Contains("口哨 #21104　已列入") &&
            shown.Contains("攔路木 #18105　未列入") && shown.Contains("AI 再生未確認"),
            "R47 里斯本事件池未分列本槽各事件或誤認再生");
        Expect(shown.Contains("從里斯本進入") && shown.Contains("獎勵分支未記錄") &&
            shown.IndexOf("地圖 #129　本槽已列入完成事件",StringComparison.Ordinal)<
            shown.IndexOf("種子 #1290101",StringComparison.Ordinal),"R33.c 入口和本槽狀態被埋在事件池明細後面");
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"rainbow.png"));
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("1290101") && !w.Text().Contains("林中小屋"),"R33.c 降級洩漏事件池");
        Console.WriteLine("R33.a–c 隔離槽 7 的漂流包、區段、日檢、陸地事件及取得狀態分流通過。");
    }

    internal static void QuestConditionLinks(string root,string work)
    {
        var db=DiscoveryCatalog.Current.Stories;
        var graph=new StoryIndex();
        graph.AddTasks(db.Tasks,db.Goals,db.Conditions);
        StoryNode[] Links(int id,int type)=>
            db.Goals[id].Conditions.SelectMany(key=>graph.Out(new("條件",0,key)))
                .Where(e=>e.Relation==StoryCondition.Label(type)).Select(e=>e.To).ToArray();
        Expect(Links(911101,37) is [{Kind:"任務",Id:910101}],
            "R31.b 提交模式 4 被當作任務，沒有查回原懸賞");
        Expect(Links(5420101,22) is [{Kind:"人物",Id:113}] && Links(5120201,22) is [{Kind:"人物",Id:122}]
            && Links(8000101,112) is [{Kind:"人物",Id:131}],"R31.b 派任或僚艦船長查到欄位編號相同的其他人物");
        Expect(Links(5210405,61).Select(n=>n.Id).SequenceEqual(Enumerable.Range(238,6)) &&
            Links(5210405,61).All(n=>n.Kind=="港口") && Links(1310101,29) is [{Kind:"港口",Id:183}],
            "R31.b 圖鑑港口或貢獻對象錯置");
        string Explain(int id)=>db.Conditions[db.Goals[id].Conditions.Single()].Describe(db);
        Expect(Explain(5420101).Contains("沈仕") && Explain(8000101).Contains("納賽爾") &&
            Explain(911101).Contains(db.Tasks[910101].Name) && Explain(5210405).Contains(WorldPorts.Name(238)),
            "R31.b 原始條件與關聯對象不同");
        var negative=new StoryCondition("negative",[37,22,112,61],[4,119,1,2],[0,0,-1,1],[0,1,0,238],null);
        graph.Groups(new("目標",1),[negative.Key],new(){[negative.Key]=negative});
        Expect(!graph.Out(new("條件",0,negative.Key)).Any(),"R31.b 缺對象或非港口圖鑑誤接其他編號");
        Console.WriteLine("R31.b 核對懸賞、派任、船長、圖鑑、港口與缺值的中文對象和關聯索引。");
    }

    internal static async Task QuestUnlinked(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Window.Width=1430;
        w.Window.Height=1010;
        w.Search.Text="#5550102";
        Expect(w.List.Items.Count==0 && !w.Text().Contains("收集黃酒"),"R31.c 提示公開未引用目標");
        w.Mode.SelectedIndex=2;
        Expect(w.Text().Contains("實測推進 2 筆") && w.Text().Contains("待實測 329 筆"),
            "R36 總表需分開條件說明與遊戲內實測");
        foreach(var (id,drink) in new[]{(5550102,"黃酒"),(5550103,"清酒"),(5550104,"蘭姆酒")})
        {
            foreach(string query in new[]{"#"+id,"收集"+drink})
            {
                w.Search.Text=query;
                Expect(w.List.Items.Cast<object>().Count(x=>x.ToString()!.Contains("#55501"))==1,
                    "R31.c 無法從未引用目標反查遠方的酒宴 "+query);
            }
        }
        w.Search.Text="#5550103";
        Expect(w.Text().Contains("331/331") && w.Text().Contains("346 組") && w.Text().Contains("589 項"),
            "R31.a 完整流程沒顯示逐項整理的結果");
        w.List.SelectedIndex=0;
        Expect(w.Text().Contains("未列入流程") && w.Text().Contains("收集清酒"),"R31.c 任務摘要未交代搜尋命中原因");
        Expect(w.Text().Contains("目前步驟尚未讀到") && !w.Text().Contains("目前步驟　維斯比總督") &&
            w.Text().Contains("維斯比總督"),"R31.b 尚無進度時任務背景被標成目前步驟，或遺漏任務背景");
        w.Click("查看進度與流程");
        await w.Idle();
        var text=w.Text();
        var graph=w.Field<ScrollViewer>("任務節點圖");
        var labels=WorldChecks.Find<TextBlock>(graph).Select(t=>t.Text).ToArray();
        Expect(labels.Contains("收集琴酒") && labels.Contains("收集龍舌蘭酒") && !labels.Contains("收集清酒"),
            "R31.b 同名節點必須各自說明要做什麼");
        var nodes=WorldChecks.Find<Button>(graph).Select(AutomationProperties.GetName)
            .Where(s=>s.StartsWith("查看節點 ")).ToArray();
        Expect(nodes.SequenceEqual(new[]{"查看節點 5550101","查看節點 5550105","查看節點 5550106","查看節點 5550107"}),
            "R31.c 把原表未引用紀錄當成必做步驟");
        Expect(text.Contains("交付對話 #5601201") && text.Contains("琴酒 × 1") && text.Contains("龍舌蘭酒 × 1") &&
            text.Contains("#5550102　收集黃酒") && text.Contains("#5550103　收集清酒") && text.Contains("#5550104　收集蘭姆酒") &&
            text.Contains("船艙貨品 #21308") && text.Contains("船艙貨品 #21307") && text.Contains("船艙貨品 #21306"),
            "R31.c 原表條件或實際扣除的物品錯誤");
        Program.Capture(w.Window,Path.Combine(work,"quest-banquet.png"));
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("5550103") && !w.Text().Contains("收集蘭姆酒"),"R31.c 降劇透仍列出未引用紀錄");
        Console.WriteLine("R31.c 查到三筆同名未引用目標、獨立核對現行四步及兩筆消耗，降級通過。");
    }
}
