using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static async Task LiveScreen(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Mode.SelectedIndex=2;
        var channel=System.Threading.Channels.Channel.CreateUnbounded<StoryFrame?>();
        int reads=0;
        bool extra=false;
        var session=Guid.NewGuid();
        StoryFrame Frame(int seq,int amount)=>new(Game.Supported,session,seq,153,42,4,104,new(1455,11,16),3,30901,
            [new(30901,1,3,[new(3090101,1,0,false,true)],[])],[],[new(23301,9)],[],[],
            [new(23301,amount)],[90101],[40101]);
        w.Window.ReadGuideFrame=async(q,token)=>
        {
            reads++;
            extra|=q.Items.Contains(36010);
            var next=await channel.Reader.ReadAsync(token);
            if (next==null) return null;
            var sample=next with {Done=[45301],Items=next.Items.Concat(new[]{new StoryStock(36010,7)})
                .Where(i=>q.Items.Contains(i.Id)).ToArray(),Cargo=next.Cargo?.Where(i=>q.Items.Contains(i.Id)).ToArray()};
            Expect(StoryWire.ValidFrame(sample,q),"WPF 替身不符合當局協定");
            return sample;
        };
        async Task Until(string text)
        {
            var end=DateTime.UtcNow.AddSeconds(8);
            while (!w.Text().Contains(text))
            {
                Expect(DateTime.UtcNow<end,"當局未顯示 "+text);
                await Task.Delay(40);
            }
        }
        w.Click("遊戲當局");
        channel.Writer.TryWrite(Frame(1,1));
        w.Click("跟隨遊戲進度");
        await Until("當局同步中");
        Expect(w.Text().Contains("場景 #42") && w.Text().Contains("最後有效") && w.Text().Contains("船艙"),"缺當局身分或來源");
        Expect(w.Text().Contains("進行中目標已讀") && w.Text().Contains("完成任務僅讀編號"),"完成目標未讀卻標全讀");
        w.Click("固定查看");
        w.Click("看攻略");
        var kind=w.Field<ComboBox>("當局來源類別");
        var search=w.Field<TextBox>("搜尋當局來源");
        search.Text="#23301";
        channel.Writer.TryWrite(Frame(2,1));
        await Until("當局船艙 1");
        channel.Writer.TryWrite(Frame(3,2));
        await Until("當局船艙 2");
        Expect(w.Text().Contains("已備齊") && w.Text().Contains("固定查看"),"船艙單獨變動未更新攻略");
        search.Text="#36010";
        channel.Writer.TryWrite(Frame(4,2));
        await Until("當局背包 7");
        Expect(extra && w.Text().Contains("紮營工具"),"手動查詢未加入非任務物品");
        kind.SelectedItem="寶物";
        search.Text="#90101";
        Expect(w.Text().Contains("列入當局發現名單") && w.Text().Contains("黑海寶藏寶箱"),"寶物缺當局判讀");
        kind.SelectedItem="沉船";
        search.Text="#40101";
        Expect(w.Text().Contains("藍魔船隊") && w.Text().Contains("列入當局發現名單") && w.Text().Contains("同版設定座標"),"沉船來源錯置");
        await w.Idle();
        Expect(!w.Text().Contains("AtlasEntry {") && w.Field<ComboBox>("當局來源對象").Text.Contains("藍魔船隊"),"下拉顯示程式欄位");
        Program.Capture(w.Window,Path.Combine(work,"sync.png"));
        channel.Writer.TryWrite(Frame(5,2) with {Wrecks=null,Cargo=null});
        await Until("沉船名單未核對");
        Expect(!w.Text().Contains("列入當局發現名單") && !w.Text().Contains("已備齊"),"缺讀保留舊結果");
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("藍魔船隊") && search.Text=="","降劇透殘留");
        channel.Writer.TryWrite(null);
        await Until("切場中");
        Expect(!w.Text().Contains("場景 #42") && !w.Text().Contains("最後有效"),"切場沿用舊場景");
        w.Click("暫停同步");
        Expect(reads>=4 && w.Text().Contains("已暫停"),"暫停失效");
        w.Click("返回已存進度");
        Console.WriteLine("R16.b 當局替身通過固定、船艙補齊、發現名單、降級與切場，實機未驗。");
    }

    internal static void LiveMaterials(string source,string work)
    {
        var hold=new TestHold();
        var watch=new GameStoryWatch();
        var data=new {PlayerShipHold=hold};
        int gen=1;
        (GameStoryIdentity,object)? Current()=>(new(gen,4,5,999,1,2,3,153,0),data);
        var query=new StoryQuery([23301],[],[]);
        hold.OnRead=()=>gen++;
        Expect(watch.Read(query,Current)==null,"讀船艙途中重載未撤銷");
        hold.OnRead=null;
        Expect(watch.Read(query,Current) is {Sequence:1,Cargo:[{Count:2}]},"重讀未重建基線");
        var frame=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,4,104,null,null,30901,
            [new(30901,1,3,[new(3090101,1,0,false,true)],[])],[],[new(23301,9),new(36010,1)],[],[],
            [new(23301,1),new(23120,0)],[90101],[40101]);
        var model=new StoryFollow();
        var goal=new StoryNode("目標",3090101);
        string Need()=>model.Catalog!.Supplies(goal).Single(x=>x.Item==23301).Describe();
        Expect(model.Accept(frame,0) && Need().Contains("船艙 1／2　缺 1 件") &&
            model.Catalog!.Supplies(new("目標",3030101)).Single(x=>x.Item==36010).Have==1,"當局誤拿背包或漏讀船艙");
        var c=model.Catalog!;
        Expect(c.ResourceState(new(AtlasKind.Treasure,90101)).Contains("列入當局發現名單") &&
            c.ResourceState(new(AtlasKind.Wreck,40101)).Contains("列入當局發現名單") &&
            c.ResourceState(new(AtlasKind.Wreck,90101)).Contains("名單未列") &&
            c.Status(new("條件",0,"PortFacility_GameEvent_Condition_55554")).Evidence.Contains("玩家船上貨品　現值 0"),
            "發現來源或明示零失真");
        model.Pin(model.Walk);
        var fixedWalk=model.Walk;
        frame=frame with {Sequence=2,Cargo=[new(23301,2),new(23120,0)]};
        Expect(model.Accept(frame,0) && model.StockChanges?.SetEquals([23301])==true && Need().Contains("已備齊") &&
            fixedWalk!=null && ReferenceEquals(model.Walk,fixedWalk),"僅船艙異動未更新或丟失固定任務");
        Expect(model.Accept(frame with {Sequence=3,Cargo=[]},0) && Need().Contains("船艙 未核對") &&
            model.Catalog!.Status(new("條件",0,"PortFacility_GameEvent_Condition_55554")).Evidence.Contains("玩家船上貨品　現值 未核對"),
            "漏項補零或沿用舊庫存");
        Expect(model.Accept(frame with {Sequence=4,Cargo=[],Wrecks=null},0) &&
            model.Catalog!.ResourceState(new(AtlasKind.Wreck,40101)).Contains("沉船名單未核對"),"沉船拒讀仍留名單");
        Console.WriteLine("R16.a 通過同槽重讀、船艙及背包分立、明示 0、缺欄及探索來源隔離。");
    }

    internal static void Observe(string source,string work)
    {
        var frame=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,4,104,new DateOnly(1455,11,16),
            5,30901,[new(30901,1,3,[new(3090101,1,0,false,true)],[])],[],[],[],[]);
        var hold=new TestHold();
        var q=new StoryQuery([23301,36010,23120],[],[]);
        var data=new {PlayerBag=hold,PlayerShipHold=hold,TreasureData=new {DiscoveryTreasures=new List<int>{90101}},
            WreckData=new {DiscoveryWreck=new List<int>{40101}}};
        var first=GameStoryData.Read(data,q,frame);
        string json=System.Text.Encoding.UTF8.GetString(StoryWire.Encode(first));
        Expect(json.Contains("\"Cargo\":[{\"Id\":23301,\"Count\":2}") && json.Contains("\"Treasures\":[90101]") &&
            json.Contains("\"Wrecks\":[40101]") && hold.CargoReads==3 && hold.Writes==0,"缺少當局船艙或尋寶讀值");
        var request=StoryWire.ReadRequest(StoryWire.Encode(new StoryRequest("SailingEra.Story/2",Game.Supported,Guid.NewGuid(),q)));
        StoryFrame? Parse(string text)=>StoryWire.ReadReply(System.Text.Encoding.UTF8.GetBytes(text),request);
        var bytes=StoryWire.Encode(new StoryReply(request.Protocol,request.Build,request.Id,first));
        var reply=System.Text.Encoding.UTF8.GetString(bytes);
        Expect(Parse(reply)!=null,"擴充回覆未通過");
        foreach (var altered in new[]{reply.Replace("[90101]","[90101,90101]"),reply.Replace("[40101]","[0]"),
            reply.Replace("\"Count\":2}","\"Count\":-1}"),reply.Replace("23301","23302"),reply.Replace("Story/2","Story/1")})
        {
            try { Parse(altered); throw new InvalidOperationException("接受錯誤來源"); }
            catch (InvalidDataException) { }
        }
        var invalid=GameStoryData.Read(new {PlayerShipHold=new object(),TreasureData=new {DiscoveryTreasures=new List<int>{1,1}},
            WreckData=new {DiscoveryWreck=new List<string>{"1"}}},q,first);
        Expect(!System.Text.Encoding.UTF8.GetString(StoryWire.Encode(invalid)).Contains("90101") &&
            invalid.Items.Length==0 && invalid.Cargo==null && invalid.Treasures==null && invalid.Wrecks==null && hold.Writes==0,"錯型別沿用上批");
        Console.WriteLine("R16.a 通過公開讀值替身、唯讀協定與分欄拒讀，未連接遊戲。");
    }

    private sealed class TestHold
    {
        internal int CargoReads,Writes,Amount=2;
        internal Action? OnRead=null;
        public int GetItemAmount(int id)=>id==23301?9:1;
        public int GetTotalCargoAmount(int id)
        {
            CargoReads++;
            OnRead?.Invoke();
            return id==23301?Amount:id==23120?0:-1;
        }
        public int GetTotalCargoAmountSuper(int id)=>++Writes;
    }

    internal static async Task PathScreen(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Click("任務進度");
        w.Click("任務與分支");
        Expect(!w.Text().Contains("GameFinish_"),"預設洩漏結局");
        w.Mode.SelectedIndex=2;
        w.Click("判讀分支與結局");
        var type=w.Field<ComboBox>("判讀類別");
        var search=w.Field<TextBox>("搜尋分支證據");
        var targets=w.Field<ComboBox>("判讀對象");
        Expect(!w.Text().Contains("GameFinish_"),"結局未收起");
        search.Text="#555820108";
        Expect(targets.Items.Count==1 && w.Text().Contains("單次互斥") && w.Text().Contains("持有未核對"),"成敗判據或 DLC 漏列");
        w.Click("等價清單");
        Expect(w.Text().Contains("#5558501"),"清單缺失敗分支");
        w.Click("流程圖");
        var steps=w.Field<ComboBox>("分支與步驟");
        steps.SelectedItem=steps.Items.Cast<object>().Single(x=>x.ToString()!.Contains("成功出口"));
        Expect(w.Text().Contains("目前節點　對話段 #5558301"),"下拉與圖未同步");
        search.Clear();
        Expect(w.Text().Contains("目前節點　對話段 #5558301"),"擴大搜尋時遺失分支");
        w.Click("上一步");
        type.SelectedItem="匯合";
        search.Text="#9970401";
        Expect(w.Text().Contains("#99703011") && w.Text().Contains("#99703014"),"同果清單不完整");
        type.SelectedItem="隱藏條件";
        Expect(targets.Items.Count==0 && w.Text().Contains("沒有明示隱藏條件"),"誤報隱藏事件");
        type.SelectedItem="追加內容";
        var hero=w.Field<ComboBox>("判讀主角");
        foreach (int id in new[]{55915,55917})
        {
            search.Text=$"#{id}";
            hero.SelectedIndex=1;
            Expect(targets.Items.Count==0,"主角交叉過濾失效");
            hero.SelectedIndex=5;
            Expect(targets.Items.Count==1 && w.Text().Contains("2401890") && w.Text().Contains("持有未核對") &&
                w.Text().Contains("共同要求") && w.Text().Contains("5591501、5591701"),"兩路交叉判據缺失");
        }
        var dlc=w.Field<ComboBox>("判讀追加內容");
        dlc.SelectedIndex=1;
        Expect(targets.Items.Count==0,"混入別的 DLC");
        hero.SelectedIndex=0;
        search.Text="#9006";
        Expect(targets.Items.Count==1 && w.Text().Contains("2224340"),"DLC 1 遺漏");
        dlc.SelectedIndex=2;
        Expect(targets.Items.Count==0,"DLC 2 含 DLC 1");
        type.SelectedItem="結局";
        Expect(targets.Items.Count==5,"未列五主角的結局事件");
        for (int i=1;i<=5;i++)
        {
            hero.SelectedIndex=i;
            Expect(targets.Items.Count==1 && w.Text().Contains($"GameFinish_{150+i}") &&
                w.Text().Contains(i==5?"動作缺鍵":"結尾動畫") && w.Text().Contains("是否達成未核對"),"結局誤接或冒認已達成");
        }
        search.Text="GameFinish_155";
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"paths.png"));
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("GameFinish_") && !w.Text().Contains("是否達成") &&
            !WorldChecks.Find<TextBox>(w.Window.PageBody).Any(x=>x.Text=="GameFinish_155"),"調低劇透留下結局");
        Console.WriteLine("R15.b 通過五主角、結局缺鍵、切換、出口、匯合與防劇透。");
    }

    internal static void Paths(string source,string work)
    {
        var c=WorldGuideChecks.Slot(source,0);
        var option=new StoryNode("選項",555820108);
        string paths=c.Status(option).Evidence;
        Expect(paths.Contains("成功出口") && paths.Contains("#5558301") && paths.Contains("失敗出口") &&
            paths.Contains("#5558501") && paths.Contains("單次互斥") && paths.Contains("持有未核對") &&
            c.Status(option).Progress=="未核對","R15.a 缺少兩個出口、互斥範圍或 DLC 判據");
        Expect(c.Status(new("對話段",9970401)).Evidence.Contains("匯合") &&
            c.Status(new("對話段",9970401)).Evidence.Contains("#99703014") &&
            c.Status(new("選項",102407)).Evidence.Contains("停止推論"),"匯合或候選判讀錯誤");
        foreach (var (kind,id,count) in new[]{("港口事件",45609,4),("一般事件",12502,3)})
        {
            var state=c.Status(new(kind,id));
            Expect(state.Requirement=="未核對" && state.Evidence.Contains($"同果 {count} 組") &&
                state.Evidence.Contains("組合方式未核對"),"多組條件被合併");
        }
        var completed=WorldGuideChecks.Slot(source,7).Status(new("委託目標",513021));
        Expect(completed.Done==true && completed.Trigger=="已觸發" && completed.Progress=="未核對" &&
            completed.Evidence.Contains("完成 是"),"目標完成不能推論已走路線");
        var hidden=new StoryNode("選項",9100001);
        var key=DiscoveryCatalog.Current.Stories.Conditions.Values.First(x=>x.Aligned && x.Types is [33] &&
            x.Param is [153] && x.Param2 is [0] && x.Amount is [1]).Key;
        c.Graph.Link(hidden,new("條件",0,key),"隱藏條件",4);
        var vice=c.Status(hidden);
        Expect(vice.Evidence.Contains("命中隱藏條件") && vice.Requirement=="未核對" && vice.Progress!="已走","反向條件當成正向");
        c.Graph.Link(hidden,hidden,"成功出口",10);
        Expect(c.Status(hidden).Evidence.Contains("循環") && !c.Graph.Branches(hidden).Any(),"循環無法停止");
        Console.WriteLine("R15.a 通過同果、歧義、循環、反向條件、多組與已走對照。");
    }

}
