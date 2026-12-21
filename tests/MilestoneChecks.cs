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
    internal static async Task ReadingDraft(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        string text;
        try
        {
            await ImpactChecks.StageDate(w.Window,source);
            w.Click("世界狀態與攻略");
            w.Click("變數與條件");
            w.Click("修改與影響試算");
            w.Mode.SelectedIndex=2;
            w.Search.Text="#70001";
            w.Field<ComboBox>("試算隊員").SelectedIndex=1;
            w.Field<CheckBox>("試算技能 116").IsChecked=true;
            w.Click("查看準備差異");
            text=w.Text();
            Expect(text.Contains("草稿與試算合計") && text.Contains("遊戲日期") && text.Contains("地理"),"缺閱讀及日期草稿前提");
        }
        finally { w.Window.ClearDraft(); await w.Window.ScanAsync(source,0); await w.Idle(); }
        Expect(!text.Contains("隔離副本已驗") && text.Contains("未涵蓋草稿合計"),"日期及閱讀草稿誤用單項證據");
        Console.WriteLine("R17.b 通過閱讀合併日期草稿不得宣稱已驗。");
    }

    internal static async Task GateDraft(string source,string work)
    {
        string root=Path.Combine(work,"WorldGate","GameData");
        foreach (var name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(source,name),path);
        }
        var original=new SaveFile(SlotSnapshot.Open(root,7).Data,7);
        var person=original.ReadContacts().Single(c=>c.Id==303);
        File.WriteAllBytes(Path.Combine(root,"PlayerData/7"),original.WithFavor(person,210));
        var disk=SlotSnapshot.Open(root,7);
        using var w=new Screen(root);
        await w.Start();
        await w.Window.ScanAsync(root,7);
        await w.Idle();
        var row=new SlotRow(disk);
        var editor=w.Window.FavorEditor(row,row.File!.ReadContacts().Single(c=>c.Id==303));
        editor.Show();
        editor.UpdateLayout();
        WorldChecks.Find<TextBox>(editor).Single(t=>AutomationProperties.GetName(t)=="目標好感度").Text="200";
        await ImpactChecks.Submit(editor,"加入草稿");
        string text;
        try
        {
            Expect(editor.Staged,"好感草稿未建立");
            await w.Window.ScanAsync(root,7);
            await w.Idle();
            w.Click("世界狀態與攻略");
            w.Click("變數與條件");
            w.Click("修改與影響試算");
            w.Mode.SelectedIndex=2;
            w.Search.Text="#303";
            w.Field<TextBox>("試算好感度").Text="650";
            w.Click("預覽修改");
            text=w.Text();
            Expect(text.Contains("已存 210") && text.Contains("草稿 200") && text.Contains("好感度 200 → 650") &&
                text.Contains("草稿與試算合計") && w.Window.DraftBar.IsVisible,"草稿對照前提");
        }
        finally { w.Window.ClearDraft(); await w.Window.ScanAsync(root,7); await w.Idle(); }
        Expect(!text.Contains("隔離副本已驗") && text.Contains("未涵蓋草稿合計") &&
            SlotSnapshot.Open(root,7).Fingerprint==disk.Fingerprint && !Directory.Exists(disk.BackupRoot),"210 → 草稿 200 → 650 借用單項證據");
        Console.WriteLine("R17.b 通過已存 210 → 草稿 200 → 預計 650 保留合計，拒絕借用單項證據。");
    }

    internal static void GateMatrix(string source,string work)
    {
        var book=DiscoveryCatalog.Current.Books.Single(b=>b.Id==70001);
        var file=new WorldVariableChecks.Sample(source,0).FileCopy();
        var reader=BookReader.ForBook(file,book).Single(r=>r.Role.Id==131);
        var favor=new WorldVariableChecks.Sample(source,7).FileCopy().ReadSocialStates().Single(r=>r.Person.Id==303);
        var geo=reader.Targets.Single(t=>t.Type==2 && t.Id==116);
        var latin=reader.Targets.Single(t=>t.Type==0 && t.Id==11);
        var a=WorldGate.Favor(Game.Supported,151,favor,650);
        var b=WorldGate.Reading(Game.Supported,153,70001,reader,[geo]);
        var c=WorldGate.Reading(Game.Supported,153,70001,reader,[latin]);
        Expect(new[]{a,b,c}.All(key=>key!=null && WorldGate.Check(key).FileVerified && !WorldGate.Check(key).MayApply) &&
            new[]{a,b,c}.Distinct().Count()==3,"未分離三個隔離範圍");
        foreach (var absent in new[]{WorldGate.Favor(Game.Supported,151,favor with {HasFavor=false},650),
            WorldGate.Favor(Game.Supported,151,favor with {Person=favor.Person with {CompletedStages=2}},650),
            WorldGate.Favor(Game.Supported,151,favor,649),WorldGate.Favor(Game.Supported,151,favor,200),
            WorldGate.Favor("999",151,favor,650),WorldGate.Favor(Game.Supported,153,favor,650),
            WorldGate.Reading(Game.Supported,153,70001,reader,[geo,latin]),
            WorldGate.Reading(Game.Supported,153,70001,reader,[]),
            WorldGate.Reading(Game.Supported,153,70002,reader,[geo]),
            WorldGate.Reading(null,153,70001,reader,[latin]),
            WorldGate.Reading(Game.Supported,153,70001,reader with {Languages=reader.Languages with {Known=[15,1]}},[latin]),
            WorldGate.Reading(Game.Supported,153,70001,reader with {Languages=reader.Languages with {Known=[1]}},[latin]),
            WorldGate.Reading(Game.Supported,153,70001,reader with {Languages=reader.Languages with {Known=[11]}},[latin]),
            WorldGate.Reading(Game.Supported,153,70001,reader with {Role=reader.Role with {Skills=reader.Role.Skills
                .Select(s=>s.Id==116?s with {Omitted=true}:s).ToArray()}},[geo])})
            Expect(!WorldGate.Check(absent).FileVerified && !WorldGate.Check(absent).MayApply,"錯誤繼承開放證據");
        var approved=new WorldProof(b!,true,true,true,true,true,true,true);
        Expect(approved.Allows(b) && !approved.Allows(a) && !approved.Allows(c) && !approved.Allows(null),
            "其他人物、操作或空鍵共用核准");
        foreach (var partial in new[]{approved with {Read=false},approved with {Preview=false},approved with {Restore=false},
            approved with {InGame=false},approved with {Reload=false},approved with {Reviewed=false},approved with {Approved=false}})
            Expect(!partial.Allows(b),"缺證放行");
        Console.WriteLine("R17.a 通過三種操作隔離、錯版、缺欄、角色及七項缺證反例。正核准僅合成判定，正式開放 0。");
    }

    internal static async Task FavorGate(string source,string work)
    {
        var disk=SlotSnapshot.Open(source,7);
        int Backups()=>Directory.Exists(disk.BackupRoot)?Directory.GetDirectories(disk.BackupRoot).Length:0;
        int copies=Backups();
        using var w=new Screen(source);
        await w.Start();
        async Task Open(int slot)
        {
            await w.Window.ScanAsync(source,slot);
            await w.Idle();
            w.Click("世界狀態與攻略");
            w.Click("變數與條件");
            w.Click("修改與影響試算");
            w.Mode.SelectedIndex=2;
            w.Search.Text="#303";
            Expect(w.List.Items.Count==1 && w.Text().Contains("好感度　·　V01"),"單項清單缺 #303");
        }
        await Open(7);
        var field=w.Field<TextBox>("試算好感度");
        void Preview(string value)
        {
            field.Text=value;
            w.Click("預覽修改");
        }
        Preview("650");
        string text=w.Text();
        Expect(text.Contains("已存 200") && text.Contains("好感度 200 → 650") && text.Contains("單項核對　好感度 #303") &&
            text.Contains("隔離副本已驗") && text.Contains("交談") && text.Contains("獨立開放核准") && text.Contains("整槽還原") &&
            !WorldChecks.Find<Button>(w.Window.PageBody).Any(b=>b.Content is string label &&
                new[]{"確認修改","套用","寫回","加入草稿","編輯好感度"}.Any(label.Contains)),"好感缺少範圍、復原或提前開放");
        WorldChecks.Find<TextBlock>(w.Window.PageBody).First(t=>t.Text.Contains("單項核對　好感度")).BringIntoView();
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"favor-gate.png"));
        Preview("649");
        Expect(!w.Text().Contains("隔離副本已驗") && w.Text().Contains("未涵蓋此操作"),"其他終值誤沿用核可");
        Preview("200");
        Expect(w.Text().Contains("無變更") && !w.Text().Contains("單項核對　"),"同值仍有資格");
        Preview("650");
        w.Click("取消預覽");
        Expect(field.Text=="200" && !w.Text().Contains("隔離副本已驗"),"取消殘留資格");
        w.Search.Text="#70001";
        Expect(w.Text().Contains("自然準備") && !w.Text().Contains("好感度　·　V01"),"由好感切到唯一書籍仍套用舊選取");
        w.Search.Text="#303";
        Expect(w.Text().Contains("好感度　·　V01") && !w.Text().Contains("隔離副本已驗"),"換回好感仍保留舊試算");
        await Open(5);
        field=w.Field<TextBox>("試算好感度");
        Preview("650");
        Expect(!w.Text().Contains("隔離副本已驗") && !w.Text().Contains("已存 200"),"換槽留下核對結果");
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("好感度　·　V01") && !w.Window.DraftBar.IsVisible && Backups()==copies &&
            SlotSnapshot.Open(source,7).Fingerprint==disk.Fingerprint,"試算改動槽或備份");
        Console.WriteLine("R17.b 通過 #303 試算頁單項、同值、異值、取消、換槽、無寫入。");
    }

    internal static async Task ReadingGate(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Click("變數與條件");
        w.Click("修改與影響試算");
        w.Mode.SelectedIndex=2;
        w.Search.Text="#70001";
        w.Field<ComboBox>("試算隊員").SelectedIndex=1;
        var geo=w.Field<CheckBox>("試算技能 116");
        var latin=w.Field<CheckBox>("試算新增語言 11");
        geo.IsChecked=true;
        w.Click("查看準備差異");
        string text=w.Text();
        Expect(text.Contains("單項核對　地理 #116") && text.Contains("隔離副本已驗") &&
            text.Contains("遊戲內閱讀") && text.Contains("另存重讀") && text.Contains("獨立開放核准") &&
            text.Contains("尚未開放直接套用") && !text.Contains("單項核對　拉丁語"),"缺獨立地理核對及未開放原因");
        latin.IsChecked=true;
        Expect(!w.Text().Contains("單項核對　地理"),"變更欄位未撤銷舊結果");
        w.Click("查看準備差異");
        Expect(w.Text().Contains("複選僅供試算") && !w.Text().Contains("隔離副本已驗"),"複選繼承單項資格");
        geo.IsChecked=false;
        w.Click("查看準備差異");
        Expect(w.Text().Contains("單項核對　拉丁語 #11") && w.Text().Contains("隔離副本已驗") &&
            !w.Text().Contains("單項核對　地理"),"語言與技能混用");
        var notice=WorldChecks.Find<TextBlock>(w.Window.PageBody).First(t=>t.Text.Contains("單項核對　拉丁語"));
        notice.BringIntoView();
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"reading-gate.png"));
        w.Click("取消試算");
        Expect(!w.Text().Contains("單項核對　拉丁語") && !w.Window.DraftBar.IsVisible,"取消未清預覽");
        Console.WriteLine("R17.a 通過地理、語言、複選、取消及未開放說明。");
    }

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
        w.Click("跟隨遊戲追蹤");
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
