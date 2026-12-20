using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static async Task SplitTransaction(string source,string work)
    {
        foreach (bool partial in new[] { true,false })
        {
            string root=Path.Combine(work,partial?"Split":"Unclear","GameData");
            foreach (string sub in new[]{"PlayerData","PlayerDataHistory"})
            {
                string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
                foreach (string name in new[]{"0","0.old","4","4.old"})
                {
                    string path=Path.Combine(source,sub,name);
                    if (File.Exists(path)) File.Copy(path,Path.Combine(dir,name));
                }
            }
            var before=SlotSnapshot.Open(root,0);
            var adjacent=SlotSnapshot.Open(root,4);
            var file=new SaveFile(before.Data,0);
            var w=new Screen(root);
            FileStream? held=null;
            await w.Start();
            try
            {
                RoleChange[] changes=[new(RoleValue.Level,17,file.Level==1 ? 2 : 1)];
                var level=new BridgeWindow.SaveEditor(w.Window,new SlotRow(before),"索引對照","等級",new TextBlock(),
                    ()=>new("調級",()=>file.WithRoleChanges(file.Hero,changes,true),
                        b=>file.VerifyRoleChanges(b,file.Hero,changes,true),true));
                level.Show();
                await ImpactChecks.Submit(level,"加入草稿");
                await w.Window.ScanAsync(root,0);
                var view=await Review(w);
                Press(view,"批次準備");
                Pending(view,21102,2);
                Press(view,"核對批次");
                Press(view,"確認加入草稿");
                view=await Review(w);
                SlotSnapshot.TestHook=step=>
                {
                    if (step!=(partial?"BetweenReplacements":"BeforeReplace")) return;
                    string path=partial ? Path.Combine(root,"PlayerData","0") :
                        Path.Combine(Directory.GetDirectories(before.BackupRoot).Single(),"manifest.json");
                    held=File.Open(path,FileMode.Open,FileAccess.Read,partial ? FileShare.Read : FileShare.None);
                    throw new IOException("暫時占用");
                };
                await ImpactChecks.Submit(view,"整批寫回");
                SlotSnapshot.TestHook=null;
                Expect(held!=null && Content(view).Contains(partial?"僅部分完成":"未查明"),"中斷分類錯誤 "+Content(view));
                Press(view,"關閉");
                await WaitForScan(w);
                if (!partial)
                {
                    view=await Review(w);
                    Expect(Content(view).Contains("未查明") && !WorldChecks.Find<Button>(view)
                        .Any(b=>Equals(b.Content,"整批寫回") && b.IsEnabled),"重開草稿後未查明仍可重送");
                    var single=w.Window.CalendarEditor(new SlotRow(before),file.ReadCalendar());
                    single.Show();
                    single.UpdateLayout();
                    Expect(!WorldChecks.Find<Button>(single).Any(b=>b.IsEnabled && b.Content is "修改並寫回草稿" or "加入草稿" or "修改"),
                        "同槽其他編輯器仍可重送");
                    single.Close();
                    view.Close();
                }
                held!.Dispose();
                var receipt=before.BackupRecords().Single();
                bool denied=false;
                try { adjacent.PreviewRestore(receipt.Path); } catch (IOException) { denied=true; }
                Expect(denied,"錯槽可還原");
                w.Window.ClearDraft();
                await w.Window.ScanAsync(root,0);
                if (partial)
                {
                    var restore=new BridgeWindow.SaveEditor(w.Window,new SlotRow(root,0),
                        "整槽還原","核對同步",new TextBlock(),null);
                    restore.Show();
                    await restore.PreviewAsync(receipt.Path);
                    await ImpactChecks.Submit(restore,"確認還原整槽");
                    Expect(restore.Result?.Fingerprint==before.Fingerprint && before.BackupRecords().Count()==2,
                        "部分完成後未先備份並還原");
                    restore.Close();
                }
                Expect(SlotSnapshot.Open(root,0).Fingerprint==before.Fingerprint &&
                    SlotSnapshot.Open(root,4).Fingerprint==adjacent.Fingerprint,"部分完成後原槽與鄰槽不符");
            }
            finally
            {
                held?.Dispose();
                SlotSnapshot.TestHook=null;
                foreach (Window v in w.Window.OwnedWindows.Cast<Window>().ToArray()) v.Close();
                w.Window.ClearDraft();
                w.Window.Close();
            }
        }
        Console.WriteLine("R18.b 部分同步、錯槽、還原視窗與重開草稿禁止重送通過。");
    }

    internal static async Task BatchRecovery(string source,string work)
    {
        string root=Path.Combine(work,"Batch","GameData");
        foreach (string sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (string name in new[]{"0","0.old","4","4.old"})
            {
                string path=Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir,name));
            }
        }
        var before=SlotSnapshot.Open(root,0);
        var adjacent=SlotSnapshot.Open(root,4);
        var file=new SaveFile(before.Data,0);
        var w=new Screen(root);
        await w.Start();
        try
        {
            await ImpactChecks.StageDate(w.Window,root);
            var view=await Review(w);
            Press(view,"批次準備");
            Pending(view,21102,2);
            Pending(view,36010,1);
            Press(view,"核對批次");
            Press(view,"確認加入草稿");
            view=await Review(w);
            var old=Path.Combine(root,"PlayerData","0.old");
            var bytes=File.ReadAllBytes(old);
            File.WriteAllBytes(old,adjacent.Data);
            await ImpactChecks.Submit(view,"整批寫回");
            Expect(Content(view).Contains("已有更新") && !before.BackupRecords().Any(),"外部變動未停寫");
            File.WriteAllBytes(old,bytes);
            int writes=0;
            SlotSnapshot.TestHook=step=>
            {
                if (step=="AfterReplace") { writes++; throw new IOException("模擬寫回後中斷"); }
            };
            await ImpactChecks.Submit(view,"整批寫回");
            SlotSnapshot.TestHook=null;
            Expect(writes==1 && Content(view).Contains("交易核對") && Content(view).Contains("主檔符合預覽") &&
                Content(view).Contains("索引符合預覽") && Content(view).Contains("禁止重送") &&
                !WorldChecks.Find<Button>(view).Any(x=>Equals(x.Content,"整批寫回") && x.IsEnabled),"中斷後未對照實存或仍可重送");
            Program.Capture(view,Path.Combine(work,"receipt.png"));
            Press(view,"關閉");
            await WaitForScan(w);
            var disk=SlotSnapshot.Open(root,0);
            var now=new SaveFile(disk.Data,0);
            var receipt=disk.BackupRecords().Single();
            Expect(receipt.Before==before.Fingerprint && receipt.After==disk.Fingerprint,"收據不符");
            Expect(now.ReadCalendar().Day==file.ReadCalendar().Day.AddDays(1) && now.ReadInventoryStock(21102).Quantity==2 &&
                now.ReadInventoryStock(36010).Quantity==1 && file.Coins==now.Coins,"淨差不符");
            Expect(!w.Window.DraftBar.IsVisible,"確認落盤後仍顯示草稿");
            Expect(adjacent.Data.SequenceEqual(SlotSnapshot.Open(root,4).Data),"鄰槽不符");
            var restored=disk.Restore(receipt.Path,disk.BackupRoot,b=>Expect(b.SequenceEqual(before.Data),"主檔還原錯誤"));
            Expect(restored.Fingerprint==before.Fingerprint && restored.BackupRecords().Count()==2 &&
                adjacent.Fingerprint==SlotSnapshot.Open(root,4).Fingerprint,"還原前未備份或未逐位元組復原");
            Console.WriteLine("R18.b 外部變動拒絕、寫回中斷查單、單次備份與還原通過。");
        }
        finally
        {
            SlotSnapshot.TestHook=null;
            foreach (Window v in w.Window.OwnedWindows.Cast<Window>().ToArray()) v.Close();
            w.Window.ClearDraft();
            w.Window.Close();
        }
    }

    internal static async Task BatchRows(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        var disk=SlotSnapshot.Open(source,0);
        var file=new SaveFile(disk.Data,0);
        int count=file.ReadInventoryStock(36010).Quantity;
        try
        {
            await ImpactChecks.StageDate(w.Window,source);
            var view=await Review(w);
            Press(view,"批次準備");
            Pending(view,36010,file.ReadInventoryStock(36010).Maximum);
            Pending(view,36011,file.ReadInventoryStock(36011).Quantity+1);
            Press(view,"核對批次");
            Expect(Content(view).Contains("第 2 列") && WorldChecks.Find<Button>(view).Any(b=>
                Equals(b.Content,"確認加入草稿") && !b.IsEnabled),"容量不足時仍可加入部分候選");
            Press(view,"移除第 2 列");
            Press(view,"移除第 1 列");
            Pending(view,36010,count+1);
            Pending(view,36010,count+2);
            Press(view,"核對批次");
            Expect(Content(view).Contains("第 1、2 列") && Content(view).Contains("目標件數衝突"),"同鍵異值未指出兩列");
            Press(view,"移除第 2 列");
            Pending(view,36010,count+1);
            Pending(view,21102,2);
            Press(view,"核對批次");
            Expect(Content(view).Contains("共用第 1 列") && Content(view).Contains("淨變更 2 項") &&
                Content(view).Contains("船員背包") && Content(view).Contains("艦隊貨艙") && Content(view).Contains("取得紀錄"),
                "漏合併、容器或取得歷史");
            var last=WorldChecks.Find<CheckBox>(view).Last();
            last.IsChecked=false;
            Expect(!WorldChecks.Find<Button>(view).Single(b=>Equals(b.Content,"確認加入草稿")).IsEnabled,
                "取消勾選後仍可套用舊預覽");
            Press(view,"核對批次");
            Expect(Content(view).Contains("淨變更 1 項"),"取消勾選仍加入");
            last.IsChecked=true;
            Press(view,"核對批次");
            await w.Idle();
            Program.Capture(view,Path.Combine(work,"batch.png"));
            Press(view,"確認加入草稿");
            await w.Idle();
            Expect(Equals(w.Window.DraftReview.Content,"草稿總表（3）"),"批次未分步加入");
            w.Click("撤回上一項");
            Expect(Equals(w.Window.DraftReview.Content,"草稿總表（2）"),"末項撤回錯誤");
            w.Click("重做");
            Expect(Equals(w.Window.DraftReview.Content,"草稿總表（3）"),"重做順序錯誤");
            view=await Review(w);
            Expect(Content(view).Contains("已存至草稿淨差") && Content(view).Contains("僅能從末項撤回") &&
                Content(view).Contains("紮營工具"),"缺整體差異或依賴次序");
            Press(view,"取消");
            Expect(disk.Fingerprint==SlotSnapshot.Open(source,0).Fingerprint && !Directory.Exists(disk.BackupRoot),"準備即寫回");
        }
        finally
        {
            foreach (Window v in w.Window.OwnedWindows.Cast<Window>().ToArray()) v.Close();
            w.Window.ClearDraft(); await w.Window.ScanAsync(source,0); await w.Idle();
        }
        Console.WriteLine("R18.a 同槽候選衝突、去重、淨差、末項撤回與重做通過。");
    }

    private static async Task WaitForScan(Screen w)
    {
        await w.Idle();
        using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
        if (!w.Window.PageBody.IsEnabled) Console.WriteLine("R18.b 關閉後主視窗仍在重掃，等待重掃完成。");
        while (!w.Window.PageBody.IsEnabled) await Task.Delay(15,timeout.Token);
        await w.Idle();
    }

    private static async Task<BridgeWindow.SaveEditor> Review(Screen w)
    {
        await w.Idle();
        ((IInvokeProvider)new ButtonAutomationPeer(w.Window.DraftReview).GetPattern(PatternInterface.Invoke)).Invoke();
        var end=DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow<end)
        {
            await Task.Delay(30);
            if (w.Window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().FirstOrDefault(x=>x.IsVisible) is { } edit)
            {
                await w.Idle();
                return edit;
            }
        }
        throw new InvalidOperationException("未開啟同槽草稿總表");
    }

    private static T Named<T>(Window view,string key) where T:FrameworkElement
    {
        view.UpdateLayout();
        return WorldChecks.Find<T>(view).SingleOrDefault(c=>AutomationProperties.GetName(c)==key)
            ??throw new InvalidOperationException("找不到 "+key);
    }
    private static string Content(Window view)
    {
        view.UpdateLayout();
        return string.Join("\n",WorldChecks.Find<TextBlock>(view).Select(t=>t.Text));
    }
    private static void Press(Window view,string name)
    {
        view.UpdateLayout();
        var button=WorldChecks.Find<Button>(view).SingleOrDefault(b=>Equals(b.Content,name));
        Expect(button?.IsEnabled==true,"缺少操作 "+name);
        button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Pending(Window view,int id,int quantity)
    {
        var menu=Named<ComboBox>(view,"批次物品");
        menu.SelectedItem=menu.Items.Cast<object>().Single(x=>x.ToString()!.EndsWith($"#{id}"));
        Named<TextBox>(view,"批次目標件數").Text=quantity.ToString();
        Press(view,"加入候選");
    }
}
