using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class PortInvestmentChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("商港貢獻與投資驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("未攔截" + reason);
    }

    // 獨立追蹤商會子表，將每張表的相對索引換回 vtable 絕對位置後，逐位元組比對整段。
    private static byte[] CommerceBody(byte[] saved, int port)
    {
        byte[] data = Packed.Inflate(saved,32*1024*1024);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Short(int p) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p));
        int Target(int p) => p+Int(p);
        int Field(int p,int index) => p+Short(p-Int(p)+4+2*index);
        int[] Children(int p,int index)
        {
            int v = Target(Field(p,index));
            return Enumerable.Range(0,Int(v)).Select(i => Target(v+4+i*4)).ToArray();
        }
        int row = Children(Target(Field(Target(12),36)),0).Single(p => Int(Field(p,0)) == port);
        int start = Target(Field(row,27)), name = Target(Field(row,1));
        var body = data[start..(name+5+Int(name))];
        void CompareTable(int table) =>
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(table-start),table-Int(table));
        foreach (int fleet in Children(row,27))
        {
            CompareTable(fleet);
            int lane = Target(Field(fleet,2));
            CompareTable(lane);
            foreach (int goods in Children(lane,5)) CompareTable(goods);
            foreach (int record in Children(fleet,3))
            {
                CompareTable(record);
                for (int field=3; field<=5; field++)
                    foreach (int cargo in Children(record,field)) CompareTable(cargo);
            }
        }
        return body;
    }

    internal static void Run(string root)
    {
        byte[] Load(int slot, bool old = false) =>
            File.ReadAllBytes(Path.Combine(root,"PlayerData",slot+(old ? ".old" : "")));
        int associations = 0, slots = 0, routes = 0, oneEndpoint = 0, trades = 0;
        for (int i=0; i<15; i++)
        {
            var file = new SaveFile(Load(i/2,i%2!=0),i/2);
            var all = file.ReadPortInvestments();
            Check(all.Length == 153 && all.All(a => WorldPorts.Kind(a.Id) == 1),"只列商港");
            var guilds = all.Where(a => a.Commerce != null).ToArray();
            associations += guilds.Length;
            Check(guilds.All(a => a.Limit == 500000 && a.InvestmentIssue == null),"商會許可與資金池上限");
            Check(file.ReadNotoriety().Length == (i < 10 ? 0 : i == 14 ? 2 : 1),"地區警戒筆數");
            foreach (var account in guilds)
            {
                var teams = file.ReadCommerceFleets(account);
                Check(teams.Length == account.Fleets,"商會商隊數不符");
                slots += teams.Length;
                routes += teams.Count(t => t.Origin != 0 && t.Destination != 0);
                trades += teams.Sum(t => t.History.Length);
                foreach (var incomplete in teams.Where(t => t.Origin != 0 && t.Destination == 0))
                {
                    oneEndpoint++;
                    Check(account.Id == 213 && incomplete.History.Length == 3,"無終點商隊仍應保留交易歷史");
                }
            }
        }
        Check(associations == 466,"跨檔商會筆數");
        Check(slots == 908 && routes == 247 && oneEndpoint == 4 && trades == 2727,"商隊航線與交易紀錄筆數");
        var first = new SaveFile(Load(0),0);
        var accounts = first.ReadPortInvestments();
        var empty = accounts.Single(a => a.Id == 101);
        Check(empty is { Contribution: 0, Commerce: null } && accounts.Single(a => a.Id == 173).Contribution == 45,
            "有值及省略貢獻值");
        Check(first.WithPortInvestment(empty,empty).SequenceEqual(Load(0)),"相同資料不得重壓");
        var added = empty with { Contribution = 1000 };
        var bytes = first.WithPortInvestment(empty,added);
        var changed = new SaveFile(bytes,0);
        var reset = changed.WithPortInvestment(added,empty);
        Check(new SaveFile(reset,0).ReadPortInvestments().SequenceEqual(accounts) &&
            Packed.Inflate(reset,32*1024*1024).Length == Packed.Inflate(bytes,32*1024*1024).Length,
            "首次新增與歸零不可重複補建");
        Reject(() => first.WithPortInvestment(empty,empty with { Trade = 1 }),"未創立商會的投資");
        Reject(() => first.WithPortInvestment(empty,empty with { Contribution = -1 }),"負數");
        Reject(() => first.WithPortInvestment(empty,empty with { Contribution = 99999 }),"套用補給港數值");
        foreach (int id in new[] { 2671,286,9999 })
            Reject(() => first.WithPortInvestment(empty with { Id = id },added with { Id = id }),"非商港");
        Reject(() => changed.WithPortInvestment(empty,added),"過期預覽");
        Reject(() => first.VerifyPortInvestment(changed.WithCoins(changed.Coins == 123 ? 124 : 123),empty,added),"夾帶金幣變更");

        var full = new SaveFile(Load(3),3);
        var original = full.ReadPortInvestments().Single(a => a.Id == 212);
        Check(original is { Trade: 500000, Population: 500000, Technology: 500000 },"三項投資上限樣本");
        var next = original with { Population = 0 };
        var edited = new SaveFile(full.WithPortInvestment(original,next),3);
        Check(edited.ReadPortInvestments().Single(a => a.Id == 212) == next,"獨立編輯單一投資");
        Reject(() => full.WithPortInvestment(original,original with { Technology = 500001 }),"超過投資許可");
        Reject(() => full.WithPortInvestment(original,original with { Limit = 999999 }),"改動許可");
        Reject(() => full.WithPortInvestment(original,original with { Trade = -1 }),"負投資");

        var source = Load(4);
        var business = new SaveFile(source,4);
        var firstTeam = business.ReadCommerceFleets(business.ReadPortInvestments().Single(a => a.Id == 101))[0];
        Check(firstTeam is { Origin: 101, Destination: 112 } &&
            firstTeam.History.Last().Sold.Any(g => g is { Id: 22109, Amount: 3, Price: 325 }) &&
            firstTeam.History.Last().Bought.Any(g => g is { Id: 22109, Amount: 3, Price: 1626 }),"同月同貨品買賣混淆");
        foreach (int id in new[] {101,104,183})
        {
            var port = business.ReadPortInvestments().Single(a => a.Id == id);
            Check(port.Fleets == 2 && port.Technology == 0 && port.Trade == (id == 183 ? 300000 : 0),"混合省略欄位樣本");
            var target = port with { Contribution = 973, Trade = 122, Population = 333, Technology = port.Limit };
            var result = business.WithPortInvestment(port,target);
            Check(CommerceBody(source,id).SequenceEqual(CommerceBody(result,id)),"商隊、航線、歷史交易及建築保持不變");
            var after = new SaveFile(result,4);
            var latest = after.WithPortInvestment(target,port);
            Check(new SaveFile(latest,4).ReadPortInvestments().SequenceEqual(business.ReadPortInvestments()),
                "補建投資後可再編輯");
        }
        Console.WriteLine("通過 15 檔商港貢獻值、466 筆商會、投資欄補建、交易紀錄保留與非法變更攔截。");
        CheckNotoriety(Load(7));
    }

    private static void CheckNotoriety(byte[] saved)
    {
        var original = new SaveFile(saved,7);
        var values = original.ReadNotoriety();
        Check(values.SequenceEqual(new RegionalNotoriety[] { new(9,10),new(6,10) }),"雙區警戒樣本");
        var bytes = Packed.Inflate(saved,32*1024*1024);
        int Read(int p) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(p));
        int main = 12+Read(12);
        int field = main+BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(main-Read(main)+4+49*2));
        int start = field+Read(field), amount = start+12, ids = start+24;
        Check(Read(amount)==2 && Read(ids)==2 && Read(ids+4)==9 && Read(ids+8)==6,"警戒向量樣本順序");
        // 原始兩區數值相同，另用不同值核對刪除時索引與值確實成對移動。
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(amount+8),20);
        var varied = new SaveFile(Packed.Deflate(bytes),7);
        var selected = varied.ReadNotoriety();
        foreach (int index in new[] { 0,1 })
        {
            var result = varied.WithNotorietyReset(selected[index]);
            var raw = Packed.Inflate(result,32*1024*1024);
            Check(raw.AsSpan(0,amount).SequenceEqual(bytes.AsSpan(0,amount)) &&
                raw.AsSpan(ids+12).SequenceEqual(bytes.AsSpan(ids+12)),"地區警戒以外資料變動");
            var after = new SaveFile(result,7);
            var other = selected[1-index];
            Check(after.ReadNotoriety().Single() == other && original.Coins == after.Coins,"未保留對照區或金幣");
            Reject(() => after.WithNotorietyReset(selected[index]),"重複解除警戒");
            var cleared = new SaveFile(after.WithNotorietyReset(other),7);
            Check(cleared.ReadNotoriety().Length == 0,"最後一區未清空");
            Reject(() => cleared.WithNotorietyReset(other),"空警戒清單");
        }
        Reject(() => varied.WithNotorietyReset(values[1]),"警戒值變動");
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(ids+8),9);
        Reject(() => new SaveFile(Packed.Deflate(bytes),7).WithNotorietyReset(values[0]),"重複地區");
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(amount),1);
        Reject(() => new SaveFile(Packed.Deflate(bytes),7).ReadNotoriety(),"警戒值數量不符");
        Console.WriteLine("通過地區警戒的單區重設、對照區保留、清空、成對移動與壞清單攔截。");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T match) yield return match;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work,"Investment","GameData");
        string backups = Path.Combine(work,"Investment","Backups");
        foreach (string name in new[] { "PlayerData/3","PlayerData/4","PlayerData/4.old","PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old" })
        {
            string target = Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(Path.Combine(source,name))) File.Copy(Path.Combine(source,name),target);
        }
        var snapshot = SlotSnapshot.Open(root,4);
        var owner = new BridgeWindow(false,root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Button Named(Window w, string text) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,text));
        async Task Idle() => await owner.Dispatcher.InvokeAsync(() => {},DispatcherPriority.ApplicationIdle,timeout.Token);
        owner.Show();
        try
        {
            await owner.ScanAsync(root,4);
            owner.Navigate(9);
            await Idle();
            Check(!Named(owner,"無地區警戒紀錄").IsEnabled,"空警戒清單可誤操作");
            owner.Navigate(3,101);
            await Idle();
            var menu = Find<ComboBox>(owner).Single(c => AutomationProperties.GetName(c) == "港口狀態");
            menu.SelectedItem = "補給港";
            owner.Rows!.SelectedIndex = 0;
            Check(!Named(owner,"貢獻與投資").IsEnabled,"補給港可誤開商會");
            menu.SelectedItem = "已有商會";
            Check(owner.Rows.Items.Count == 87 && owner.Rows.SelectedItem == null,"商會篩選誤選商港");
            owner.Filter!.Text = "101";
            await Idle();
            var open = Named(owner,"貢獻與投資");
            Check(open.IsEnabled,"商港編輯未啟用");
            ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            var editor = owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
            async Task Click(string title)
            {
                var button = Named(editor,title);
                Check(button.IsEnabled,"按鈕停用 " + title);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                await Idle();
            }
            var fields = Find<TextBox>(editor).ToDictionary(t => AutomationProperties.GetName(t));
            var original=new SaveFile(snapshot.Data,4).ReadPortInvestments();
            var london=original.Single(a=>a.Id==101);
            var nameBox=fields["商會名稱"];
            Check(nameBox.Text==london.Commerce,"商會名稱未依所選港口載入");
            nameBox.Text=original.Single(a=>a.Id==104).Commerce ?? throw new InvalidDataException("缺少對照商會");
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t=>t.Text.Contains("#104") && t.Text.Contains("重複")) &&
                SlotSnapshot.Open(root,4).Fingerprint==snapshot.Fingerprint,"同名商會未攔截或已寫入");
            nameBox.Text="北海航運商會";
            var teams = Find<ComboBox>(editor).Single(c => AutomationProperties.GetName(c) == "商會商隊");
            var logs = Find<ComboBox>(editor).Single(c => AutomationProperties.GetName(c) == "商隊交易紀錄");
            Check(logs.Items.Count == 2 && Find<TextBlock>(editor).Any(t => t.Text.Contains("英格蘭花呢 × 3（325）") &&
                t.Text.Contains("英格蘭花呢 × 3（1,626）")),"交易明細未分買賣");
            teams.SelectedIndex = 1;
            Check(!logs.IsEnabled && logs.Items.Count == 0 && Find<TextBlock>(editor).Any(t => t.Text == "沒有交易紀錄。"),
                "空商隊繼續顯示上一隊交易");
            teams.SelectedIndex = 0;
            fields["貢獻值"].Text = "999";
            await Click("補滿資金池");
            fields["技術投資"].Text = "500001";
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t => t.Text.Contains("每項投資餘額")),"超額未顯示原因");
            fields["技術投資"].Text = "123";
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t => t.Text.Contains("#101") && t.Text.Contains("1,000 → 999") &&
                t.Text.Contains("技術投資　0 → 123") && t.Text.Contains($"{london.Commerce} → 北海航運商會")),"未確認編輯港口與前後值");
            Check(SlotSnapshot.Open(root,4).Fingerprint == snapshot.Fingerprint,"預覽誤寫入");
            await Click("確認寫回");
            var result = editor.Result ?? throw new InvalidDataException("投資寫回失敗");
            var read = new SaveFile(SlotSnapshot.Open(root,4).Data,4);
            Check(read.ReadPortInvestments().SequenceEqual(original.Select(a=>a.Id!=101 ? a : a with
                { Contribution=999,Trade=500000,Population=500000,Technology=123,Commerce="北海航運商會" })),"商會改名和投資寫回不符");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            owner.Navigate(3);
            await Idle();
            owner.Filter!.Text="北海航運";
            await Idle();
            Check(owner.Rows!.Items.Count==1 && Find<TextBlock>(owner).Any(t=>t.Text.Contains("#101") &&
                t.Text.Contains("北海航運商會")),"新名稱未能找回倫敦商會");
            var restored = result.Restore(result.BackupPath!,backups,
                bytes => Check(bytes.AsSpan().SequenceEqual(snapshot.Data),"還原內容不符"));
            Check(restored.Fingerprint == snapshot.Fingerprint && File.ReadAllBytes(Path.Combine(root,"PlayerData/3"))
                .SequenceEqual(File.ReadAllBytes(Path.Combine(source,"PlayerData/3"))),"還原整組或相鄰槽變動");
            Console.WriteLine("通過商港與商會名稱篩選、改名、貢獻與投資預覽、寫回、相鄰槽與備份還原。");
            var slot = SlotSnapshot.Open(root,7);
            await owner.ScanAsync(root,7);
            owner.Navigate(9);
            await Idle();
            var reset = Named(owner,"地區警戒");
            ((IInvokeProvider)new ButtonAutomationPeer(reset).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            editor = owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
            Find<ComboBox>(editor).Single(c => AutomationProperties.GetName(c) == "選擇警戒地區").SelectedIndex = 1;
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t => t.Text.Contains("印度洋  #6") && t.Text.Contains("東南亞  #9")) &&
                SlotSnapshot.Open(root,7).Fingerprint == slot.Fingerprint,"所選與保留地區預覽");
            await Click("確認寫回");
            var changed = editor.Result ?? throw new InvalidDataException("地區警戒寫回失敗");
            Check(new SaveFile(changed.Data,7).ReadNotoriety().Single() is { Area: 9, Value: 10 },"對照區變動");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            var undo = changed.Restore(changed.BackupPath!,backups,
                bytes => Check(bytes.AsSpan().SequenceEqual(slot.Data),"地區警戒還原內容不符"));
            Check(undo.Fingerprint == slot.Fingerprint,"還原地區警戒整組雜湊");
            Console.WriteLine("通過地區警戒介面的切換、預覽、保留對照區、寫回及還原。");
        }
        finally { owner.Close(); }
    }
}
