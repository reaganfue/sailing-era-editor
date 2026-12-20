using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SailingEra;

internal static class ResearchChecks
{
    internal static void Vocabulary(string source,string work)
    {
        var s=DiscoveryCatalog.Current.Stories;
        Expect(StoryCondition.Label(41)=="酒館人物好感" && StoryCondition.Label(114)=="陸地探索目標" &&
            StoryCondition.Label(18)=="補給取得" && StoryCondition.Label(45)=="條件類型 #45","R12.a 條件名稱缺漏或臆測");
        Expect(s.Actions["RoleLeave_GameAction_1139"].Name=="人物離隊" &&
            s.Actions["RoleBack_GameAction_1139"].Name=="人物重新入隊" &&
            s.Actions["CostItem_GameAction_5200301"].Name=="消耗物品" &&
            s.Actions.Values.All(a=>!a.Name.Contains("未核對")),"R12.a 動作未按同版列舉中文化");
        Console.WriteLine("R12.a 通過同版條件與動作中文化，保留未知 45。");
    }

    internal static void Candidates(string source,string work)
    {
        var c=WorldGuideChecks.Slot(source,0);
        var missing=new StoryNode("條件",0,"Port_GameEvent_Condition_55580");
        c.Graph.Link(new("選項",700),missing,"啟用",2,"同鍵對照",true);
        c.Graph.Link(new("選項",700),missing,"啟用",2,"同鍵對照",true);
        c.Graph.Link(new("選項",700),missing,"隱藏",4,"反向對照",true);
        c.Local!.Conditions.Add("short",new("short",[41,45],[1],[1],[0],null));
        var rows=c.Candidates;
        var port=rows.Single(x=>x.Key==missing);
        Expect(port.Links.Length==3 && port.Sources.Contains("港口事件 #55580") && !port.Sources.Contains("設施事件") &&
            port.Sources.Contains("位置 2") && port.Sources.Contains("位置 4"),"R12.b 缺鍵多來源或重複項錯誤");
        Expect(rows.Any(x=>x.Key==new StoryNode("動作",0,"GameFinish_155") && x.Sources.Contains("#5599999")) &&
            rows.Any(x=>x.Key==new StoryNode("一般事件",54011) && x.Detail.Contains("5400901")) &&
            rows.Any(x=>x.Key==new StoryNode("設施事件",54011) && x.Group=="未掛接" && x.Detail.Contains("5401101")),
            "R12.b 同號誤接或漏動作");
        Expect(rows.Any(x=>x.Key.Token=="vessels_leak_process_cond" && x.Detail.Contains("111 / 3 / 0") && x.Next.Contains("重讀")) &&
            rows.Any(x=>x.Key.Kind=="委託條件" && x.Key.Token=="short" && x.Group=="欄位錯長" && x.Detail.Contains("停止配對")) &&
            !c.Variables.Any(v=>v.Code=="V11"),"R12.b 原值、錯長或候選誤入正式目錄");
        Expect(rows.Count(x=>x.Group=="語意待驗" && x.Origins.Contains(new StoryNode("一般事件",12502)))==3 &&
            WorldGuideChecks.Slot(source,7).Candidates.Any(x=>x.Key==new StoryNode("委託條件",0,"513021")),
            "具名條件的判讀仍待驗");
        Console.WriteLine($"R12.b 通過跨表、缺鍵、同鍵多來源、原值、短向量及未升格，含合成對照 {rows.Length} 列。");
    }

    private sealed class Screen(string root):IDisposable
    {
        internal readonly BridgeWindow Window=new(false,root) {ShowInTaskbar=false,ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,Width=960,Height=620};
        private readonly SlotSnapshot before=SlotSnapshot.Open(root,0);
        internal async Task Start()
        {
            Window.Show();
            await Window.ScanAsync(before.GameDataPath,0);
            await Idle();
            Click("世界狀態與攻略");
        }
        internal Task Idle()=>Window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
        internal T Field<T>(string name) where T:FrameworkElement
        {
            Window.UpdateLayout();
            return WorldChecks.Find<T>(Window.PageBody).SingleOrDefault(t=>AutomationProperties.GetName(t)==name)
                ?? throw new InvalidOperationException("找不到 "+name);
        }
        internal ComboBox Mode=>Field<ComboBox>("劇透層級");
        internal TextBox Search=>Field<TextBox>("搜尋世界狀態");
        internal ComboBox List=>Field<ComboBox>("世界狀態對象");
        internal void Click(string name)
        {
            Window.UpdateLayout();
            var b=WorldChecks.Find<Button>(Window).SingleOrDefault(b=>AutomationProperties.GetName(b)==name || Equals(b.Content,name));
            Expect(b?.IsEnabled==true,"缺少入口 "+name);
            b!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        internal string Text()
        {
            Window.UpdateLayout();
            return string.Join("\n",WorldChecks.Find<TextBlock>(Window.PageBody).Select(t=>t.Text));
        }
        public void Dispose()
        {
            bool changed=Window.DraftBar.IsVisible || Window.OwnedWindows.Count!=0 ||
                SlotSnapshot.Open(before.GameDataPath,0).Fingerprint!=before.Fingerprint;
            Window.ClearDraft();
            Window.Close();
            Expect(!changed,"查詢意外開啟編輯、改動草稿或存檔");
        }
    }

    internal static async Task ResearchPage(string source,string work)
    {
        using var screen=new Screen(source);
        await screen.Start();
        screen.Click("攻略與查證");
        screen.Click("變數候選");
        Expect(screen.List.Items.Count==0 && screen.Text().Contains("完整流程"),"候選提前可見");
        screen.Mode.SelectedIndex=2;
        Expect(screen.List.Items.Count>0,"無輸入未掃描");
        screen.Field<ComboBox>("查證類別").SelectedItem="引用待查";
        screen.Search.Text="#55580";
        Expect(screen.List.Items.Count==1 && screen.Text().Contains("Port_GameEvent_Condition_55580") &&
            screen.Text().Contains("僅供查證"),"R12.c 缺鍵不唯一或混入其他表");
        Expect(screen.Text().Contains("單一引用") && screen.Text().Contains("本槽未核對"),"缺少證據分級或本槽可見性");
        screen.Click("回查港口事件 #55580");
        Expect(screen.Text().Contains("港口事件　#55580") && !screen.Text().Contains("PortFacility_GameEvent_Condition_55580"),"跳錯來源表");
        screen.Click("返回原查詢");
        Expect(screen.Search.Text=="#55580" && screen.List.SelectedIndex==0 &&
            Equals(screen.Field<ComboBox>("查證類別").SelectedItem,"引用待查"),"返回遺失候選");
        screen.Field<ComboBox>("查證類別").SelectedItem="跨表同號";
        screen.Search.Text="#54011";
        Expect(screen.List.Items.Count==2,"同號篩選缺少未掛接的一端");
        screen.Field<ComboBox>("查證類別").SelectedItem="語意待驗";
        screen.Search.Text="#12502";
        screen.List.SelectedIndex=0;
        Expect(screen.Text().Contains("具存檔對照") && screen.Text().Contains("原始標記"),"一般事件缺少對照");
        screen.Field<ComboBox>("查證類別").SelectedIndex=0;
        screen.Search.Text="vessels_leak_process_cond";
        Expect(screen.Text().Contains("111 / 3 / 0"),"原鍵查不到候選");
        await screen.Idle();
        Program.Capture(screen.Window,Path.Combine(work,"research.png"));
        screen.Field<ComboBox>("查證類別").SelectedItem="語意待驗";
        screen.Mode.SelectedIndex=0;
        Expect(screen.Search.Text=="" && screen.List.Items.Count==0 && !screen.Text().Contains("vessels_leak_process_cond"),"降劇透洩漏");
        screen.Mode.SelectedIndex=2;
        screen.Search.Text="#55580";
        await screen.Window.ScanAsync(source,7);
        await screen.Idle();
        screen.Click("攻略與查證");
        screen.Click("變數候選");
        screen.Mode.SelectedIndex=2;
        Expect(screen.Search.Text=="","候選換槽未清除");
        screen.Field<ComboBox>("查證類別").SelectedItem="語意待驗";
        screen.Search.Text="#513021";
        bool Expanded()
        {
            screen.Window.UpdateLayout();
            return WorldChecks.Find<TextBlock>(screen.Window.PageBody).Any(t=>t.IsVisible && t.Text.Contains("位置 1　→　委託條件 513021"));
        }
        Expect(!Expanded(),"目標引用提前展開");
        screen.Click("回查委託目標 #513021");
        Expect(Expanded(),"未精確列出目標引用");
        Console.WriteLine("R12.c 通過窄窗、分類、來源往返、降劇透與切槽。");
    }

    private static void Expect(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException("世界查證失敗，"+message);
    }
}
