using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static async Task QuestFork(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Window.Width=1400;
        w.Window.Height=970;
        w.Mode.SelectedIndex=2;
        w.Search.Text="#627201";
        w.List.SelectedIndex=0;
        w.Click("查看進度與流程");
        w.Click("查看節點 62720102");
        await w.Idle();
        var flow=w.Field<ScrollViewer>("任務節點圖");
        var options=WorldChecks.Find<Button>(flow).Where(b=>AutomationProperties.GetName(b).StartsWith("對話選項 ")).ToArray();
        Expect(options.Length==2 && options[0].TranslatePoint(new Point(),flow).X==options[1].TranslatePoint(new Point(),flow).X,
            "R27.b 人造之人缺少兩個可按的對話分支");
        w.Click("對話選項 62704042");
        Expect(w.Text().Contains("選取分支") && w.Text().Contains("需要留住孩子們") && Marked(w).Length==0,
            "分支檢視錯誤或預覽變成已觸發");
        Program.Capture(w.Window,Path.Combine(work,"quest-fork.png"));
        Expect(w.Text().Contains("6270406") && !w.Text().Contains("唉，你說得對。"),"分支結果混入另一條出口");
        w.Click("清單");
        Expect(w.Text().Contains("選取分支") && w.Text().Contains("6270406"),"切到清單丟失已選對話出口");
        w.Click("節點圖");
        Expect(w.Text().Contains("選取分支") && w.Text().Contains("6270406"),"切回圖丟失已選對話出口");
        w.Click("返回所屬步驟");
        w.Click("清單");
        Expect(!w.Text().Contains("選取分支") && w.Field<Border>("選取步驟 62720102")!=null,"已返回的選項再次被選中");
        w.Click("節點圖");
        w.Click("對話選項 62704042");
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("需要留住孩子們") && !w.Text().Contains("62704042"),"降級仍可見選項");
        w.Mode.SelectedIndex=2;
        w.Search.Text="#53105";
        w.List.SelectedIndex=0;
        w.Click("查看進度與流程");
        var graph=w.Field<ScrollViewer>("任務節點圖");
        var links=WorldChecks.Find<Button>(graph).Where(b=>AutomationProperties.GetName(b).StartsWith("接任務關聯 ")).ToArray();
        Expect(links.Length==2 && w.Text().Contains("關聯任務") && !w.Text().Contains("擇一取得"),
            "R27.b 同段對話的兩個任務交接沒有列入圖內，或被誤判為互斥");
        w.Click("接任務關聯 53207");
        Expect(w.Text().Contains("關聯依據") && w.Text().Contains("5320201"),"接任務分支未顯示同版關聯");
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("需要留住孩子們") && !w.Text().Contains("62704042") &&
            !w.Text().Contains("5320201"),"降級仍可見選項或後續對話");
    }

    internal static async Task TreasureKinds(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Window.Width=1300;
        w.Window.Height=940;
        w.Click("大地圖與尋寶");
        var type=w.Field<ComboBox>("尋寶類別");
        Expect(type.Items.Contains("生成與掉落"),"R30.c 未區分任務寶物與生成來源");
        type.SelectedItem="生成與掉落";
        Expect(!w.Text().Contains("0_-6") && !w.Text().Contains("E130,N32"),"R30.c 提示公開位置");
        w.Mode.SelectedIndex=2;
        var filter=w.Field<ComboBox>("細分類別");
        filter.SelectedItem="陸地尋寶";
        w.Search.Text="#3001";
        Expect(w.List.Items.Count==1 && w.Text().Contains("0_-6") && w.Text().Contains("95101"),"R30.e 陸地目標圖格配對");
        Expect(w.Text().Contains("依事件判定"),"陸地目標不應沿用普通挖掘事件規則");
        filter.SelectedItem="陸地事件";
        w.Search.Text="#99995";
        Expect(w.List.Items.Count==1 && w.Text().Contains("可重複") && !w.Text().Contains("95101"),"普通陸地挖掘混入固定寶物");
        w.Search.Clear();
        filter.SelectedItem="海上漂浮物";
        w.Search.Text="#10101";
        Expect(w.List.Items.Count==1 && w.Text().Contains("水糧") && !w.Text().Contains("聯絡地圖"),"R30.d 漂浮物誤用同號任務寶物");
        w.Search.Clear();
        filter.SelectedItem="航行事件";
        Expect(w.List.Items.Count>0,"R30.d 缺航行事件");
        var rule=w.Field<ComboBox>("生成規則");
        rule.SelectedItem="可重複事件（有寶物）";
        Expect(w.List.Items.Count==3 && w.List.Items.Cast<object>().All(x=>new[]{7,8,9}.Any(i=>x.ToString()!.Contains("#"+i+"　"))),
            "R30.c 可重複且能取得寶物的三個航行事件沒有單獨列出");
        w.List.SelectedIndex=0;
        Expect(w.Text().Contains("可重複") && w.Text().Contains("未核對"),"R30.d 未分開事件重複及寶箱再生");
        Program.Capture(w.Window,Path.Combine(work,"treasure-origins.png"));
        w.Click("查對應寶物 #96002");
        Expect(w.List.SelectedItem?.ToString()!.Contains("#96002")==true,"同一航行事件未定位實際寶物");
        w.Click("返回來源");
        Expect(w.List.Items.Count==3 && filter.SelectedItem?.ToString()=="航行事件" &&
            rule.SelectedItem?.ToString()=="可重複事件（有寶物）","返回來源後失去生成或事件篩選");
        type.SelectedItem="寶物";
        filter.SelectedItem="獨特寶物（物品唯一）";
        Expect(w.List.Items.Count==24,"R30.c 獨特寶物未按物品欄分開");
        filter.SelectedIndex=0;
        rule.SelectedItem="可重複事件（有寶物）";
        Expect(w.List.Items.Count==2 && w.List.Items.Cast<object>().All(x=>x.ToString()!.Contains("#9600")),
            "R30.c 事件關聯沒有歸回兩個寶物");
        rule.SelectedIndex=0;
        w.Search.Text="#10178";
        Expect(w.Text().Contains("唯一") && w.Text().Contains("刷新"),"R30.c 缺獨特性與刷新規則");
        Program.Capture(w.Window,Path.Combine(work,"treasure-card.png"));
    }

    internal static async Task QuestReference(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        Expect(!w.Text().Contains("1,035") && !w.Text().Contains("1035 筆目標"),"提示洩漏原表統計");
        w.Mode.SelectedIndex=2;
        w.Search.Text="採珠人與撒謊者";
        Expect(w.Text().Contains("345 筆任務") && w.Text().Contains("已配對 1035") &&
            w.Text().Contains("部分可判讀 331"),"R28.a 缺全表攻略覆蓋及部分判讀數");
        w.List.SelectedIndex=0;
        w.Click("查看進度與流程");
        w.Click("攻略詳情");
        Expect(w.Text().Contains("5310106") && w.Text().Contains("條件第 1 組"),"R28.b 完整攻略沒有對應步驟與判讀依據");
        w.Click("人物與地點");
        w.Click("地點");
        w.Search.Text="#129";
        Expect(w.Text().Contains("W10,N38") && w.Text().Contains("出港點"),"R29.b 里斯本缺少出港點航行座標");
    }

    internal static async Task AtlasMenus(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Click("大地圖與尋寶");
        w.Mode.SelectedIndex=2;
        Expect(w.Text().Contains("尋寶類別") && w.Text().Contains("取得狀態"),"R30.a 缺分類及取得狀態下拉");
        var kind=w.Field<ComboBox>("尋寶類別");
        var state=w.Field<ComboBox>("取得狀態");
        kind.SelectedItem="寶物";
        int all=w.List.Items.Count;
        Expect(all==132,"寶物清單不完整");
        int total=0;
        foreach (string label in new[]{"已取得","未取得","未核對"})
        {
            state.SelectedItem=label;
            total+=w.List.Items.Count;
            Expect(w.List.Items.Cast<object>().All(x=>x.ToString()!.Contains(label)),"取得狀態與清單不一致 "+label);
        }
        Expect(total==all,"取得篩選有漏列或重疊");
        state.SelectedIndex=0;
        w.Search.Text="#10178";
        await w.Idle();
        Expect(w.List.Items.Count==1 && w.Text().Contains("寶物介紹") && w.Text().Contains("遊戲物品 #10178") &&
            w.Text().Contains("E70,N26"),"R30.b 未呈現對應寶物說明或航行座標");
        Program.Capture(w.Window,Path.Combine(work,"treasure-filter.png"));
        w.Search.Clear();
        kind.SelectedItem="物品來源";
        state.SelectedItem="已取得";
        int gained=w.List.Items.Count;
        state.SelectedItem="未取得";
        Expect(gained>0 && w.List.Items.Count>0,"持有及未取得物品篩選沒有正反例");
    }

    internal static async Task QuestChart(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Window.Width=1300;
        w.Window.Height=900;
        w.Search.Text="採珠人與撒謊者";
        w.List.SelectedIndex=0;
        w.Click("查看進度與流程");
        await w.Idle();
        var text=w.Text();
        Expect(text.Contains("節點圖") && text.Contains("清單") && text.Contains("選取步驟") &&
            text.Contains("中文變數") && text.Contains("目前值") && text.Contains("判斷依據"),
            "R27.b 預設未呈現可選節點圖與判讀卡");
        var graph=w.Field<ScrollViewer>("任務節點圖");
        var before=w.Field<Button>("查看節點 5310105");
        var now=w.Field<Button>("查看節點 5310106");
        Expect(before.TranslatePoint(new Point(),graph).X<now.TranslatePoint(new Point(),graph).X &&
            WorldChecks.Find<TextBlock>(graph).Any(t=>t.Text.Contains("→")),"任務流程沒有橫向連線");
        Program.Capture(w.Window,Path.Combine(work,"quest-graph.png"));
        w.Click("查看節點 5310105");
        Expect(w.Field<Border>("選取步驟 5310105")!=null && AutomationProperties.GetName(Marked(w).Single()).Contains("5310106"),
            "點已完成步驟改變目前進度");
        w.Click("清單");
        Expect(w.Field<Border>("選取步驟 5310105")!=null && w.Field<StackPanel>("任務步驟清單")!=null,
            "切換清單遺失選取");
        w.Click("節點圖");
        Expect(w.Field<ScrollViewer>("任務節點圖")!=null,"切回節點圖失效");
    }

    internal static async Task QuestRail(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.List.SelectedIndex=0;
        await w.Idle();
        Expect(w.Text().Contains("任務與事件") && w.Text().Contains("任務說明"),"R27.a 選取後失去左欄任務清單");
        ListBox Rail()=>w.Field<ListBox>("任務側欄");
        Expect(Rail().Items.Count==3 && Rail().SelectedIndex>=0,"任務側欄沒有顯示全部結果");
        int other=Rail().SelectedIndex==0?1:0;
        Rail().SelectedIndex=other;
        Expect(w.List.SelectedIndex==other && w.Text().Contains("任務說明"),"側欄未同步第一層");
        w.Click("查看進度與流程");
        await w.Idle();
        Expect(Rail().SelectedIndex==other && w.Text().Contains("任務流程圖"),"進入第二層遺失清單");
        Rail().SelectedIndex=other==0?1:0;
        Expect(w.Text().Contains("任務說明") && !w.Text().Contains("任務流程圖"),"R27.a 第二層換任務未先顯示說明");
        w.Click("查看進度與流程");
        await w.Idle();
        var diagram=w.Field<ScrollViewer>("任務節點圖");
        Expect(Rail().TranslatePoint(new Point(),w.Window.PageBody).Y<diagram.TranslatePoint(new Point(),w.Window.PageBody).Y &&
            diagram.ActualWidth>w.Window.Viewport.ViewportWidth*.7,"R27.a 窄版側欄沒有改為上下排列");
        w.Field<ComboBox>("側欄進度").SelectedItem="已完成";
        w.Click("篩選");
        Expect(w.List.Items.Count==1 && w.Field<ComboBox>("進度").SelectedItem?.ToString()=="已完成",
            "左欄篩選沒有同步進度");
    }

    internal static async Task QuestRoute(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Click("遊戲當局");
        var frames=System.Threading.Channels.Channel.CreateUnbounded<StoryFrame>();
        w.Window.ReadGuideFrame=async (_,token)=>await frames.Reader.ReadAsync(token);
        frames.Writer.TryWrite(new(Game.Supported,Guid.NewGuid(),1,153,3,0,237,null,null,53103,
            [new(53103,5,null,[new(5310305,5,0,false,true)],[]),
             new(53204,2,null,[new(5320402,2,0,false,true)],[])],[],[],[],[]));
        w.Click("跟隨遊戲進度");
        using var limit=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(!w.Text().Contains("當局同步中")) await Task.Delay(30,limit.Token);
        w.Click("跟隨遊戲追蹤");
        Expect(w.Text().Contains("公平的交易") && w.Text().Contains("麻六甲"),"R24.a 主線未帶到啟用的支線");
        Expect(WorldChecks.Find<Button>(w.Field<ScrollViewer>("任務節點圖")).Any(b=>
            AutomationProperties.GetName(b)=="關聯支線 公平的交易"),"R27.b 主線節點圖缺實際支線");
        w.Click("關聯支線 公平的交易");
        Expect(w.Text().Contains("支線步驟") && w.Text().Contains("麻六甲") && Marked(w).Length==1,"支線高亮或選取不正確");
        w.Click("查看節點 5310305");
        await w.Idle();
        var related=WorldChecks.Find<Expander>(w.Window.PageBody).SingleOrDefault(e=>Equals(e.Header,"查看支線「公平的交易」"));
        Expect(related!=null,"R24.a 主線缺少原地展開支線的入口");
        related!.IsExpanded=true;
        await w.Idle();
        Expect(WorldChecks.Find<TextBlock>(related).Any(t=>t.Text.Contains("麻六甲")) &&
            w.Text().Contains("傷疤與藥草"),"支線缺少目前步驟或離開原主線");
        related.IsExpanded=false;
        w.Mode.SelectedIndex=2;
        w.Click("跟隨遊戲追蹤");
        await w.Idle();
        var cards=WorldChecks.Find<Border>(w.Window.PageBody).Where(b=>
            AutomationProperties.GetName(b).StartsWith("目前步驟 ") ||
            AutomationProperties.GetName(b).StartsWith("預覽步驟 ")).ToArray();
        Expect(cards.Length>=6 && AutomationProperties.GetName(cards[4]).Contains("5310305") &&
            cards.Take(4).All(b=>WorldChecks.Find<TextBlock>(b).Any(t=>t.Text.Contains("待確認"))),
            "R23.flow 未讀到的早期目標被排在當前步驟之後或誤標後續");
        var viewport=w.Window.Viewport;
        double top=cards[4].TranslatePoint(new Point(),viewport).Y;
        Expect(top>=0 && top+cards[4].ActualHeight<=viewport.ViewportHeight,
            $"R23.flow 當前卡被較早的未知步驟擠到畫面外 {top}");
        var branch=w.Field<ComboBox>("分支與步驟");
        branch.SelectedItem=branch.Items.Cast<object>().First(x=>x.ToString()!.Contains("#5310306"));
        Expect(w.Text().Contains("正在查看") && Marked(w).Length==1 &&
            AutomationProperties.GetName(Marked(w)[0]).Contains("5310305"),
            "R24.d 查看他步應指出選取，同時保持遊戲進度高亮");
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("交還鑽石") && !w.Text().Contains("5310306") &&
            w.Text().Contains("麻六甲") && !w.Text().Contains("正在查看"),"R26.b 降級洩漏未啟用的交還鑽石");
        w.Click("暫停同步");
        w.Click("返回已存進度");
    }

    internal static async Task QuestStock(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Click("遊戲當局");
        var frames=System.Threading.Channels.Channel.CreateUnbounded<StoryFrame>();
        int received=0;
        var session=Guid.NewGuid();
        w.Window.ReadGuideFrame=async (query,token)=>
        {
            var frame=await frames.Reader.ReadAsync(token);
            received++;
            return frame with {Items=frame.Items.Where(i=>query.Items.Contains(i.Id)).ToArray()};
        };
        async Task Push(int sequence,int? quantity)
        {
            var frame=new StoryFrame(Game.Supported,session,sequence,153,3,0,237,null,null,null,
                [new(10702,1,null,[new(1070201,1,0,false,true)],[]),
                 new(30302,1,null,[new(3030201,1,0,false,true)],[]),
                 new(53090,1,null,null,[])],[],quantity.HasValue?[new(31002,quantity.Value)]:[],[],[]);
            frames.Writer.TryWrite(frame);
            using var limit=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
            while(received<sequence) await Task.Delay(30,limit.Token);
            await w.Idle();
        }
        w.Click("跟隨遊戲進度");
        await Push(1,null);
        var task=w.Field<ComboBox>("當局任務");
        var text=w.Text();
        Expect(text.Contains("部分可讀") && text.Contains("未讀到進度 1") && text.Contains("待查 0"),
            "R26.c 缺目標欄應計入未讀到，不能顯示已讀全或普通待查");
        void Open(int id)
        {
            task.SelectedItem=task.Items.Cast<object>().Single(x=>x.ToString()!.Contains("#"+id));
            w.Click("查看進度與流程");
        }
        Open(10702);
        Expect(Marked(w).Length==1 && w.Text().Contains("威廉") && w.Text().Contains("休達"),"R23.a 啟用送威廉未顯示人名與目的地");
        w.Click("返回任務列表");
        Open(30302);
        Expect(w.Text().Contains("背包") && !w.Text().Contains("缺 1"),"未讀庫存被當作零");
        w.Click("返回任務列表");
        await Push(2,0);
        Expect(w.Text().Contains("特魯希略") && w.Text().Contains("缺 1"),"R26.a 未選取清單未隨背包更新");
        Open(30302);
        Expect(w.Text().Contains("特魯希略") && w.Text().Contains("缺 1"),"R24.c 明示 0 仍未查到補貨地");
        Expect(WorldChecks.Find<TextBlock>(w.Field<ScrollViewer>("任務節點圖")).Any(t=>t.Text.Contains("特魯希略")),
            "R27.c 缺補貨地點節點");
        w.Click("試看補足長矛後");
        Expect(w.Text().Contains("0 → 1") && w.Text().Contains("仍須交付") && Marked(w).Length==1,"R27.c 試看缺口未分開交付與數量");
        await Push(3,1);
        Expect(w.Text().Contains("未穿戴") && w.Text().Contains("哈瓦那") && !w.Text().Contains("缺 1"),
            "R24.c 純庫存變化未重算交付指引");
        await Push(4,null);
        Expect(w.Text().Contains("確認") && w.Text().Contains("背包") && !w.Text().Contains("現有 1"),
            "R24.c 缺讀沿用舊庫存");
        w.Click("暫停同步");
        w.Click("返回已存進度");
    }

    internal static async Task QuestLive(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Click("遊戲當局");
        var frames=System.Threading.Channels.Channel.CreateUnbounded<StoryFrame?>();
        int readSequence=0;
        bool asked=false;
        bool checkedCrew=false;
        bool itemAsked=false;
        bool eventItemAsked=false;
        bool endClueAsked=false;
        bool childClueAsked=false;
        w.Window.ReadGuideFrame=async (q,token)=>
        {
            var frame=await frames.Reader.ReadAsync(token);
            if (frame==null) return null;
            readSequence++;
            asked=q.Clues.Contains(10178);
            checkedCrew=q.Roles.Contains(111) && q.Roles.Contains(120) && !q.Roles.Contains(316);
            itemAsked=q.Items.Contains(10038);
            eventItemAsked=q.Items.Contains(10100);
            endClueAsked=q.Clues.Contains(10181);
            childClueAsked=q.Clues.Contains(5221402);
            return frame with {Clues=frame.Clues.Where(x=>q.Clues.Contains(x.Id)).ToArray()};
        };
        var session=Guid.NewGuid();
        StoryFrame Frame(int sequence,int track,int collected=0)=>new(Game.Supported,session,sequence,153,3,0,129,
            new(1455,10,30),null,track,[new(53090,1,null,[new(5309001,1,0,false,true)],[]),
            new(50101,1,null,Enumerable.Range(1,4).Select(i=>new StoryObjective(5010100+i,1,0,i<=collected,i>collected)).ToArray(),[])],
            [],[],[],[new(10178,true,0)]);
        async Task Wait(Func<bool> visible,string message)
        {
            var end=DateTime.UtcNow.AddSeconds(8);
            while(!visible()){Expect(DateTime.UtcNow<end,message);await Task.Delay(25);}
        }
        frames.Writer.TryWrite(Frame(1,53090));
        w.Click("跟隨遊戲進度");
        await Wait(()=>w.Text().Contains("當局同步中"),"R26.a 未讀取當局");
        var task=w.Field<ComboBox>("當局任務");
        Expect(task.SelectedIndex<0 && w.Text().Contains("海上尋寶") && w.Text().Contains("單擺停轉之時") &&
            !w.Text().Contains("SOP"),"R26.a 初次同步未保留全部任務，誤入第二層");
        var search=w.Field<TextBox>("搜尋當局任務");
        search.Text="第烏";
        Expect(task.Items.Count==0,"提示層尚未讀到線索卻能搜到地標");
        search.Clear();
        w.Click("跟隨遊戲追蹤");
        Expect(w.Text().Contains("核對線索") && !w.Text().Contains("25465.2"),"R23.c 缺線索未提示補查或仍顯示位置");
        w.Click("返回任務列表");
        task.SelectedItem=task.Items.Cast<object>().Single(o=>o.ToString()!.Contains("海上尋寶"));
        Expect(w.Text().Contains("任務說明") && !w.Text().Contains("SOP"),"當局選取未先顯示說明");
        w.Click("查看進度與流程");
        frames.Writer.TryWrite(Frame(2,53090));
        await Wait(()=>readSequence==2,"第二次讀取未回覆");
        Expect(asked,"當局沒有要求海上尋寶線索 10178");
        Expect(checkedCrew,"UG30 當局沒有核對固定夥伴名冊，或混入同名人物");
        await w.Idle();
        string text=w.Text();
        Expect(Marked(w).Length==1 && text.Contains("第烏") && text.Contains("九棵椰樹") &&
            text.Contains("25465.2") && text.Contains("9410.8") && !text.Contains("長崎"),"F 高亮步驟缺失或同名座標錯位");
        Program.Capture(w.Window,Path.Combine(work,"quest-sea.png"));
        var mapNodes=WorldChecks.Find<TextBlock>(w.Field<ScrollViewer>("任務節點圖")).Select(t=>t.Text).ToArray();
        Expect(mapNodes.Any(t=>t.Contains("寶藏傳聞")) && mapNodes.Contains("E70,N26") &&
            mapNodes.Any(t=>t.Contains("核對任務簿")) && mapNodes.Count(t=>t=="→")>=3,
            "R27.c 單一尋寶目標未拆出線索、定位和取寶後的核對動作");
        CheckTreasureStep(w);
        w.Click("清單");
        await w.Idle();
        CheckTreasureStep(w);
        w.Click("節點圖");
        await w.Idle();
        var node=w.Field<Button>("查看節點 5309001");
        System.Windows.Input.FocusManager.SetFocusedElement(w.Window,node);
        Expect(System.Windows.Input.FocusManager.GetFocusedElement(w.Window)==node,"尋寶節點焦點基線");
        frames.Writer.TryWrite(Frame(3,50101));
        await Wait(()=>w.Text().Contains("追蹤 #50101"),"當局切換追蹤未更新");
        CheckTreasureStep(w);
        Expect(System.Windows.Input.FocusManager.GetFocusedElement(w.Window)==w.Field<Button>("查看節點 5309001"),
            "R26.a 同一步刷新後遺失節點焦點");
        Expect(Marked(w).Length==1 && task.SelectedItem!.ToString()!.Contains("海上尋寶"),"同步後遺失尋寶任務");
        Expect(w.Text().Contains("25465.2") && Marked(w).Length==1,"固定任務被換掉");
        var finished=Frame(4,50101);
        var model=new StoryFollow();
        model.Accept(Frame(1,53090),model.Generation);
        model.Pin(model.Walk);
        var pinned=model.Walk;
        model.Accept(Frame(2,53090) with {Doing=[new(53090,1,null,null,[])]},model.Generation);
        Expect(pinned!=null && ReferenceEquals(model.Walk,pinned),"R26.a 未配對的當局同號不能改綁已固定的任務");
        frames.Writer.TryWrite(finished with { Doing=[finished.Doing![1]],Done=[53090] });
        await Wait(()=>readSequence==4,"未回覆完成名單");
        await w.Idle();
        Expect(w.Text().Contains("海上尋寶") && w.Text().Contains("這項任務已完成") &&
            !w.Text().Contains("25465.2") && Marked(w).Length==0 && !w.Text().Contains("已完成 0 步"),
            "R26.a 固定任務完成後仍顯示座標、遺失名稱或被隱藏");
        w.Click("跟隨遊戲追蹤");
        Expect(Marked(w).Length==4 && !w.Text().Contains("25465.2"),"並行步驟未全部高亮或沿用舊座標");
        var parallel=Marked(w);
        var flow=w.Field<ScrollViewer>("任務節點圖");
        Expect(w.Text().Contains("同組目標") && !w.Text().Contains("擇一取得") &&
            parallel.Select(t=>t.TranslatePoint(new Point(),flow).X).Distinct().Count()==1,
            "R27.b 同組並行目標沒有上下排列或誤作擇一");
        Program.Capture(w.Window,Path.Combine(work,"quest-parallel.png"));
        var partial=Frame(5,50101,1);
        frames.Writer.TryWrite(partial with {Doing=[partial.Doing![1]],Done=[53090]});
        await Wait(()=>Marked(w).Length==3,"同局進度前進後高亮未轉移");
        Expect(!Marked(w).Any(b=>AutomationProperties.GetName(b).Contains("5010101")),"已完成仍高亮");
        Expect(w.Field<Border>("選取步驟 5010102")!=null,"R27.b 自動顯示應前進到第一個未完成目標");
        var rail=w.Field<ListBox>("任務側欄");
        rail.SelectedIndex=rail.SelectedIndex==0?1:0;
        Expect(w.Text().Contains("任務說明") && !w.Text().Contains("任務流程圖"),"當局側欄換項應先讀說明");
        w.Click("返回任務列表");
        Expect(w.Text().Contains("任務列表") && Marked(w).Length==0,"返回後仍有流程");
        var reloaded=Guid.NewGuid();
        frames.Writer.TryWrite(Frame(1,53090) with {SessionId=reloaded});
        await Wait(()=>readSequence==6,"缺重讀批次");
        await w.Idle();
        Expect(task.SelectedIndex==-1 && Marked(w).Length==0,"同槽重讀沿用上一局單項或步驟");
        frames.Writer.TryWrite(Frame(2,53090) with {SessionId=reloaded});
        await Wait(()=>readSequence==7,"缺重讀的線索批次");
        await w.Idle();
        search.Text="第烏";
        Expect(task.Items.Count==1 && task.Items[0]!.ToString()!.Contains("海上尋寶"),"R25.a 已揭露的第烏查不到海上尋寶");
        search.Clear();
        w.Mode.SelectedIndex=2;
        var prior=Frame(3,0) with {SessionId=reloaded,TracingTask=null,Doing=[],Done=[11203],Clues=[]};
        async Task Deliver(StoryFrame value)
        {
            int n=readSequence;
            frames.Writer.TryWrite(value);
            await Wait(()=>readSequence>n,"UG30 未讀取下一個當局批次");
            await w.Idle();
        }
        bool ChildVisible()=>WorldChecks.Find<Button>(w.Window.PageBody).Any(b=>Equals(b.Content,"返回前篇"));
        await Deliver(prior);
        search.Text="#11203";
        Expect(task.Items.Count==1,"UG30 前篇同號候選未顯示");
        task.SelectedIndex=0;
        w.Click("查看進度與流程");
        w.Click("查看接續任務");
        await w.Idle();
        Expect(ChildVisible(),"UG30 未進入候選後篇");
        var rescue=prior with {Sequence=4,Doing=[new(11204,1,null,[new(1120401,1,0,false,true)],[])]};
        await Deliver(rescue);
        Expect(ChildVisible() && Marked(w).Length==1 && w.Text().Contains("解救丹尼爾"),"UG30 已接取的同一後篇應更新到目前目標");
        await Deliver(rescue with {Sequence=5,Doing=[new(11203,1,null,[],[]),rescue.Doing![0]],Done=[]});
        Expect(w.Text().Contains("同號任務的目標無法核對") && !ChildVisible(),"UG30 無法配對的前篇未撤回後篇");
        await Deliver(rescue with {Sequence=6});
        Expect(!ChildVisible() && w.Text().Contains("解救丹尼爾"),"UG30 前篇重現時只能重新提供入口，不可復活舊子頁");
        Console.WriteLine("UG30 固定完成名單後開後篇、同局接取、同號失配及回復通過。");
        w.Click("返回任務列表");
        var delivery=prior with {Sequence=7,Doing=[new(51102,4,null,[new(5110204,4,0,false,true)],[])],Done=[51101]};
        await Deliver(delivery);
        await Deliver(delivery with {Sequence=8,Items=[new(10038,0)]});
        Expect(itemAsked,"UG30 未查詢 #10038");
        search.Text="#51101";
        task.SelectedIndex=0;
        w.Click("查看進度與流程");
        Expect(!w.Text().Contains("背包 0 件") && !ChildVisible(),"R56 阿布杜拉不應收到靜間的接續任務");
        w.Click("返回任務列表");
        search.Clear();
        // 精致茶具屬於靜間的朱印航線，改以相符的主角開新局，重播同一組庫存變化。
        delivery=delivery with {Hero=151,SessionId=Guid.NewGuid(),Sequence=1};
        await Deliver(delivery);
        await Deliver(delivery with {Sequence=2,Items=[new(10038,0)]});
        Expect(itemAsked,"UG30 靜間當局未查詢 #10038");
        search.Text="#51101";
        task.SelectedIndex=0;
        w.Click("查看進度與流程");
        Expect(w.Text().Contains("背包 0 件"),"UG30 未在前篇回讀後篇的精致茶具");
        await Deliver(delivery with {Sequence=3,Items=[new(10038,1)]});
        Expect(w.Text().Contains("背包 1 件") && !w.Text().Contains("背包 0 件"),"UG30 前篇接續卡沒有更新後篇庫存");
        Console.WriteLine("UG30 固定前篇只看接續卡，後篇精致茶具變動反映最新值。");
        w.Click("返回任務列表");
        search.Clear();
        var eventFrame=prior with {SessionId=Guid.NewGuid(),Hero=155,Sequence=1,Done=[15501]};
        await Deliver(eventFrame);
        search.Text="#15501";
        task.SelectedIndex=0;
        w.Click("查看進度與流程");
        await Deliver(eventFrame with {Sequence=2,Items=[new(10100,0)]});
        Expect(eventItemAsked && w.Text().Contains("差 1 件"),"R56 後續事件未查詢物品或未顯示缺額");
        await Deliver(eventFrame with {Sequence=3,Items=[new(10100,1)]});
        Expect(w.Text().Contains("差 0 件") && !w.Text().Contains("差 1 件"),"R56 舊事件缺額未更新");
        await Deliver(eventFrame with {Sequence=4});
        Expect(w.Text().Contains("件數未讀") && !w.Text().Contains("差 0 件"),"R56 缺讀沿用舊件數");
        Console.WriteLine("R56 後續事件物品查詢、補齊及缺讀通過。");
        w.Click("返回任務列表");
        search.Clear();
        var endFrame=prior with {SessionId=Guid.NewGuid(),Sequence=1,Done=[50101]};
        await Deliver(endFrame);
        search.Text="#50101";
        task.SelectedIndex=0;
        w.Click("查看進度與流程");
        await Deliver(endFrame with {Sequence=2,Clues=[new(10181,true,0)]});
        await Deliver(endFrame with {Sequence=3,Clues=[new(10181,true,0)]});
        void ExpandReview()=>WorldChecks.Find<Expander>(w.Window.PageBody)
            .Single(e=>Equals(e.Header,"核對收尾與線索")).IsExpanded=true;
        ExpandReview();
        Expect(endClueAsked && w.Text().Contains("當局持有 是"),"R61 完成頁未要求並回讀線索");
        await Deliver(endFrame with {Sequence=4});
        Expect(!w.Text().Contains("當局持有 是") && w.Text().Contains("當局未讀取此紀錄"),"R61 線索缺讀保留舊狀態");
        w.Click("返回任務列表");
        search.Clear();
        var crewFrame=prior with {SessionId=Guid.NewGuid(),Sequence=1,Done=[11003],Roles=[new(111,true,21,true)]};
        await Deliver(crewFrame);
        await Deliver(crewFrame with {Sequence=2});
        search.Text="#11003";
        task.SelectedIndex=0;
        w.Click("查看進度與流程");
        Expect(w.Text().Contains("威尼斯 · 酒館") && w.Text().Contains("差 9 級"),"R61 未顯示接取位置與隊員差額");
        await Deliver(crewFrame with {Sequence=3,Roles=[new(111,true,29,true)]});
        Expect(w.Text().Contains("差 1 級") && !w.Text().Contains("差 9 級"),"R61 隊員等級更新未反映");
        Console.WriteLine("R61 原圖回讀收尾線索、缺讀撤回與同行話題等級差額通過。");
        w.Click("返回任務列表");
        search.Clear();
        var childFrame=prior with {SessionId=Guid.NewGuid(),Hero=152,Sequence=1,Done=[522032],
            Doing=[new(52103,5,null,[new(5210303,5,0,false,true)],[])]};
        Expect(new WorldCatalog(childFrame).CurrentGoals(new("任務",52103)).Single()==new StoryNode("目標",5210303),
            "R61.b 主線進度必須對應有效的第五組目標");
        await Deliver(childFrame);
        search.Text="#52103";
        task.SelectedIndex=0;
        w.Click("查看進度與流程");
        w.Click("接任務關聯 522032");
        w.Click("查看接續任務");
        await Deliver(childFrame with {Sequence=2,Clues=[new(5221402,true,0)]});
        await Deliver(childFrame with {Sequence=3,Clues=[new(5221402,true,0)]});
        Expect(ChildVisible() && childClueAsked && w.Text().Contains("完成名單只有編號") &&
            WorldChecks.Find<Expander>(w.Window.PageBody).Any(e=>Equals(e.Header,"核對收尾與線索")),
            "R61.b 由主線開已完成支線未提示識別限制或漏讀子頁線索");
        w.Click("接續任務 52103");
        Expect(w.Text().Contains("當局持有 是") && !w.Text().Contains("查看關聯任務") &&
            !w.Text().Contains("港口圖鑑"),"R61.b 回查主線未見線索、提早要求五港或產生循環");
        w.Click("返回前篇");
        await Deliver(childFrame with {Sequence=4});
        await Deliver(childFrame with {Sequence=5});
        Expect(!childClueAsked && !ChildVisible(),"R61.b 返回主線仍查隱藏的支線");
        Console.WriteLine("R61.b 從主線回查已完成支線，子圖線索讀取、收尾與返回通過。");
        w.Click("暫停同步");
        Expect(!w.Text().Contains("單擺停轉之時") && task.Items.Count==0,"暫停殘留任務");
        w.Click("返回已存進度");
    }

    private static void CheckTreasureStep(Screen w)
    {
        var card=w.Field<Border>("選取步驟 5309001");
        Expect(!WorldChecks.Find<Expander>(card).Any(x=>Equals(x.Header,"查看海圖位置")) &&
            !WorldChecks.Find<Viewbox>(card).Any(x=>AutomationProperties.GetName(x)=="世界海圖定位") &&
            !w.Text().Contains("查看海圖位置"),"R35 尋寶任務仍有海圖展開區");
        Expect(w.Text().Contains("E70,N26") && w.Text().Contains("九棵椰樹") && w.Text().Contains("查位置與來源"),
            "R35 移除海圖影響文字座標、地標或查詢");
    }

    internal static async Task QuestSavedTreasure(string root,string work)
    {
        var journal=new SaveFile(File.ReadAllBytes(Path.Combine(root,"PlayerData","0")),0).ReadDiscoveryJournal();
        if (!journal.Any(e=>e.Category=="進行中任務" &&
            e.TaskData?.Goals.Any(g=>g.Id==5309001 && g.Active==true && g.Done!=true)==true) ||
            !journal.Any(e=>e.Category=="現有線索" && e.Id==10178))
        {
            Console.WriteLine("未執行 R35 已存第烏畫面，隔離第 0 槽需有進行中的海上尋寶與寶藏傳聞。");
            return;
        }
        using var w=new Screen(root);
        await w.Start();
        w.Search.Text="第烏";
        Expect(w.List.Items.Count==1,"R35 需要有第烏寶藏傳聞的隔離樣本");
        w.List.SelectedIndex=0;
        w.Click("查看進度與流程");
        await w.Idle();
        CheckTreasureStep(w);
        w.Click("清單");
        await w.Idle();
        CheckTreasureStep(w);
        Console.WriteLine("R35 已存第烏節點及清單保留座標、移除展開區通過。");
    }

    private static Border[] Marked(Screen w)
    {
        w.Window.UpdateLayout();
        return WorldChecks.Find<Border>(w.Window.PageBody)
            .Where(b=>AutomationProperties.GetName(b).StartsWith("目前步驟 ")).ToArray();
    }

    internal static async Task QuestSteps(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        w.Search.Text="採珠人與撒謊者";
        Expect(w.List.SelectedIndex==-1 && w.List.Items.Count==1 && w.Text().Contains("任務列表"),
            "R23.list 篩到單筆卻擅自進入單項");
        w.List.SelectedIndex=0;
        Expect(w.Text().Contains("任務說明"),"第一層說明");
        w.Click("查看進度與流程");
        await w.Idle();
        var text=w.Text();
        var current=Marked(w);
        Expect(text.Contains("任務流程圖") && text.Contains("現在做") && text.Contains("已完成 5 步") &&
            current.Length==1 && AutomationProperties.GetName(current[0]).Contains("5310106") &&
            WorldChecks.Find<TextBlock>(current[0]).Any(x=>x.Text.Contains("阿拉伯半島東部")) &&
            current[0].Background is SolidColorBrush color && color.Color!=Colors.White,
            "R23.flow 實際第六步未高亮，缺少可照做的行動或完成數");
        Program.Capture(w.Window,Path.Combine(work,"quest-steps.png"));
        Expect(text.Contains("✓ 5") && text.Contains("▶ 目前 6"),"R23.flow 當前與已完成步驟沒有連成流程");
        var viewport=w.Window.Viewport;
        var y=current[0].TranslatePoint(new Point(),viewport).Y;
        Expect(y>=0 && y+current[0].ActualHeight<=viewport.ViewportHeight,
            $"R23.flow 進入第二層後目前步驟在畫面外 {y} / {viewport.ViewportHeight}");
        w.Click("返回任務列表");
        Expect(w.Search.Text=="採珠人與撒謊者" && w.List.SelectedIndex<0 &&
            w.Text().Contains("任務列表") && Marked(w).Length==0,"篩選返回遺失或仍在 SOP");
        w.Click("已完成任務");
        w.List.SelectedIndex=0;
        w.Click("查看進度與流程");
        Expect(Marked(w).Length==0 && !w.Text().Contains("現在做"),"完成任務仍被指派動作");
    }

    internal static async Task QuestList(string root,string work)
    {
        using var w=new Screen(root);
        await w.Start();
        var list=w.List;
        var overview=w.Text();
        Expect(list.SelectedIndex==-1 && list.Items.Count==3 &&
            new[]{"採珠人與撒謊者","海上的毛賊","瞭望安排"}.All(overview.Contains),
            "R23.list 未選時要同列兩個進行中及一個已完成，不能只顯示一項");
        Program.Capture(w.Window,Path.Combine(work,"quest-index.png"));
        Expect(overview.Contains("有行動") && overview.Contains("待查") && overview.Contains("未讀到") &&
            overview.Contains("部分") && overview.Contains("未分類") && overview.Contains("已完成 1"),
            "R26.c 可見任務數與攻略覆蓋未分開");
        var title=WorldChecks.Find<TextBlock>(w.Window.PageBody).First(t=>t.Text.StartsWith("採珠人與撒謊者"));
        Expect(title.TranslatePoint(new Point(),w.Window.Viewport).Y<w.Window.Viewport.ViewportHeight,
            "最小視窗首次進入無任務名稱可見");
        list.SelectedItem=list.Items.Cast<object>().Single(x=>x.ToString()!.Contains("採珠人與撒謊者"));
        string summary=w.Text();
        Expect(summary.Contains("任務說明") && summary.Contains("黑鴉旗幟") &&
            summary.Contains("阿拉伯半島東部") && !summary.Contains("任務流程圖") && !summary.Contains("根欄"),
            "R23.list 下拉應先看有內容的簡介和目前目標");
        w.Click("清除篩選");
        Expect(list.SelectedIndex==-1 && w.Text().Contains("瞭望安排"),"R23.list 清除後未還原全部");
        w.Click("篩選");
        w.Field<ComboBox>("進度").SelectedItem="已完成";
        Expect(list.Items.Count==1 && list.SelectedIndex==-1 && w.Text().Contains("任務列表") &&
            w.Text().Contains("全部任務") && !w.Text().Contains("任務說明"),"R23.list 單筆未追蹤應保留全部");
        w.Click("清除篩選");
        w.Search.Text="查無此任務測試";
        Expect(list.Items.Count==0 && w.Text().Contains("沒有符合") && !w.Text().Contains("黑鴉旗幟"),"空結果殘留先前資料");
    }
}
