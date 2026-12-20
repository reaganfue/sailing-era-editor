using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using static SailingEra.ImpactChecks;
using static SailingEra.WorldChecks;

namespace SailingEra;

internal static class ApplyChecks
{
    private static void Expect(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("R11 單項套用驗收失敗，"+reason);
    }

    internal static async Task Run(string source,string work)
    {
        string root=Path.Combine(work,"ReadingApply","GameData");
        string[] names=["PlayerData/0","PlayerData/0.old","PlayerData/4","PlayerData/4.old",
            "PlayerDataHistory/0","PlayerDataHistory/0.old"];
        foreach (string name in names)
        {
            string target=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source,name),target);
        }
        var baseline=SlotSnapshot.Open(root,0);
        var owner=new BridgeWindow(false,root) {WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-12000,Top=-12000,Width=960,Height=620,ShowInTaskbar=false,ShowActivated=false};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(100));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        async Task Ready()
        {
            await Idle();
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
        }
        T Field<T>(Window window,string name) where T:FrameworkElement
        {
            window.UpdateLayout();
            return Find<T>(window).SingleOrDefault(t=>AutomationProperties.GetName(t)==name)
                ?? throw new InvalidOperationException("R11 缺少欄位 "+name);
        }
        static bool Shows(Window window,string text)=>Find<TextBlock>(window).Any(t=>t.Text.Contains(text));
        async Task<BridgeWindow.SaveEditor> Open()
        {
            await Ready();
            owner.Navigate(9);
            await Idle();
            Find<Button>(owner).Single(b=>Equals(b.Content,"發現與任務")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Field<ComboBox>(owner,"發現與任務類別").SelectedItem="閱讀找線索";
            owner.Filter!.Text="70001";
            await Idle();
            Expect(owner.Rows!.SelectedItem is DiscoveryEntry {Id:70001},"書目");
            var open=Find<Button>(owner).Single(b=>Equals(b.Content,"準備閱讀"));
            ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            var editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            Field<ComboBox>(editor,"閱讀隊員").SelectedIndex=1;
            await Idle();
            return editor;
        }
        const string opt="單項連動核對";
        void Choose(BridgeWindow.SaveEditor dialog,string field)
        {
            Field<CheckBox>(dialog,opt).IsChecked=true;
            Field<CheckBox>(dialog,field).IsChecked=true;
        }
        bool Unchanged()=>SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint && !Directory.Exists(baseline.BackupRoot);
        owner.Show();
        try
        {
            await owner.ScanAsync(root,0);
            await StageDate(owner,root);
            string shared=Path.Combine(root,"PlayerDataHistory","0.old");
            byte[] saved=File.ReadAllBytes(shared);
            var conflict=await Open();
            Choose(conflict,"技能 116");
            await Submit(conflict,"核對明細");
            try
            {
                File.AppendAllText(shared,"!");
                await Submit(conflict,"加入草稿");
                Expect(!conflict.Staged && Shows(conflict,"已有更新") && Equals(owner.DraftReview.Content,"草稿總表（1）"),
                    "核對後共用索引異動仍加入草稿");
            }
            finally {File.WriteAllBytes(shared,saved);}
            await Submit(conflict,"取消");
            Expect(Unchanged(),"拒絕過期預覽仍寫回");
            Console.WriteLine("R11.a 核對後共用索引異動拒絕加入草稿，保留日期。");
            var edit=await Open();
            Choose(edit,"技能 116");
            var menu=Field<ComboBox>(edit,"閱讀隊員");
            menu.SelectedIndex=0;
            await Idle();
            Expect(!Find<CheckBox>(edit).Any(b=>AutomationProperties.GetName(b)==opt),"切換隊員仍提供原人的單項核對");
            menu.SelectedIndex=1;
            await Idle();
            Expect(Field<CheckBox>(edit,opt).IsChecked==false && Field<CheckBox>(edit,"技能 116").IsChecked==false,
                "切換後沿用舊選擇");
            Choose(edit,"技能 116");
            Field<CheckBox>(edit,"新增語言 11").IsChecked=true;
            await Submit(edit,"加入草稿");
            Expect(!edit.Staged && Shows(edit,"一次只選一項") && Unchanged(),"複選未拒絕");
            Field<CheckBox>(edit,"新增語言 11").IsChecked=false;
            await Submit(edit,"修改並寫回草稿");
            Expect(edit.Result==null && !edit.Staged && Unchanged(),"確認前不應寫入");
            var preview=Field<TextBlock>(edit,"變更明細").Text;
            Expect(preview.Contains("遊戲日期") && preview.Contains("地理") && preview.Contains("1 → 2") &&
                preview.Contains("仍缺") && preview.Contains("拉丁語") && preview.Contains("共用門檻") &&
                preview.Contains("撤回") && preview.Contains("還原"),"未列日期、個人、剩餘缺口、旁及或復原方式");
            Expect(!preview.Contains("未掌握 → 新增"),"未選語言仍列為要新增");
            Program.Capture(edit,Path.Combine(work,"world-apply.png"));
            await Submit(edit,"返回編輯");
            await Submit(edit,"加入草稿");
            Expect(!edit.Staged && Unchanged() && Field<TextBlock>(edit,"變更明細").Text==preview,"加入草稿跳過核對");
            await Submit(edit,"加入草稿");
            await Ready();
            Expect(edit.Staged && Equals(owner.DraftReview.Content,"草稿總表（2）") && Unchanged(),"單項未加入同槽日期草稿");
            async Task CheckDraft(bool added)
            {
                var current=await Open();
                var reader=(BookReader)Field<ComboBox>(current,"閱讀隊員").SelectedItem;
                Expect(reader.Role.Id==131 && reader.Role.Skills.Single(s=>s.Id==116).Value==(added?2:1) &&
                    reader.Languages.Known.SequenceEqual([15]) &&
                    reader.Targets.Single(t=>t.Type==2 && t.Id==116).Selectable!=added,"撤回或重做後的值、同值或隊員錯誤");
                await Submit(current,"取消");
            }
            await CheckDraft(true);
            owner.DraftUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Ready();
            Expect(Equals(owner.DraftReview.Content,"草稿總表（1）") && Unchanged(),"撤回破壞既有草稿");
            await CheckDraft(false);
            try
            {
                File.AppendAllText(shared,"!");
                owner.DraftRedo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Ready();
                Expect(Equals(owner.DraftReview.Content,"草稿總表（1）") && owner.Source.Text.Contains("停止重做") &&
                    owner.DraftRedo.IsVisible,"撤回後外部改檔仍重做舊預覽或遺失先前草稿");
                await CheckDraft(false);
            }
            finally {File.WriteAllBytes(shared,saved);}
            Console.WriteLine("R11.d 共用索引變更後拒絕重做，保留日期與撤回前的重做項。");
            owner.DraftRedo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Ready();
            await CheckDraft(true);
            Expect(Equals(owner.DraftReview.Content,"草稿總表（2）") && Unchanged(),"重做未保留日期或提前寫回");
            Console.WriteLine("R11.a 通過單項、複選拒絕、明細雙重確認、日期草稿、同值、撤回與重做。");
            owner.ClearDraft();
            await owner.ScanAsync(root,0);
            await Ready();
            var before=new SaveFile(baseline.Data,0);
            void VerifyOthers()
            {
                foreach (string name in names.Skip(1))
                    Expect(File.ReadAllBytes(Path.Combine(root,name)).SequenceEqual(File.ReadAllBytes(Path.Combine(source,name))),
                        "非目標檔案異動 "+name);
            }
            foreach (string field in new[]{"技能 116","新增語言 11"})
            {
                var writing=await Open();
                Choose(writing,field);
                await Submit(writing,"修改");
                Expect(writing.Result==null && SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint &&
                    Shows(writing,"單項套用") && Shows(writing,"下次在遊戲讀取此槽時生效"),"單項未經獨立確認或缺少生效說明");
                if (field=="技能 116")
                {
                    try
                    {
                        File.AppendAllText(shared,"!");
                        await Submit(writing,"確認修改");
                        Expect(writing.Result==null && Shows(writing,"已有更新") && !Directory.Exists(baseline.BackupRoot) &&
                            File.ReadAllBytes(Path.Combine(root,names[0])).SequenceEqual(baseline.Data),"外部異動仍寫回或未停下");
                    }
                    finally {File.WriteAllBytes(shared,saved);}
                    await Submit(writing,"返回編輯");
                    await Submit(writing,"核對明細");
                }
                await Submit(writing,"確認修改");
                await Ready();
                string backup=writing.Result?.BackupPath ?? throw new IOException("R11 缺少單項備份");
                var disk=SlotSnapshot.Open(root,0);
                var actual=new SaveFile(disk.Data,0);
                Expect(SlotSnapshot.ReadBackup(backup).Fingerprint==baseline.Fingerprint &&
                    disk.Fingerprint==writing.Result.Fingerprint && disk.Fingerprint!=baseline.Fingerprint,"備份或重讀不符");
                bool skill=field=="技能 116";
                if (skill) before.VerifyRoleChanges(disk.Data,131,[new(RoleValue.Skill,116,2)]);
                else before.VerifyRoleLanguages(disk.Data,[new(131,[11])]);
                var role=actual.ReadRoles().Single(r=>r.Id==131);
                Expect(role.Skills.Single(s=>s.Id==116).Value==(skill?2:1) && role.Skills.Single(s=>s.Id==113).Value==99 &&
                    actual.ReadRoleLanguages().Single(r=>r.RoleId==131).Known.SequenceEqual(skill?new[]{15}:new[]{15,11}) &&
                    actual.ReadRoles().Single(r=>r.Id==153).Skills.SequenceEqual(before.ReadRoles().Single(r=>r.Id==153).Skills) &&
                    actual.ReadGrowth(131)==before.ReadGrowth(131) &&
                    actual.ReadBookEntries().Single(b=>b.Id==70001).State=="未讀 · 缺少線索" &&
                    actual.ReadDiscoveryJournal().SequenceEqual(before.ReadDiscoveryJournal()),"單項寫入連動其他欄位");
                VerifyOthers();
                try {SlotSnapshot.Open(root,4).PreviewRestore(backup);Expect(false,"允許還原到錯槽");}
                catch (IOException ex) when (ex.Message.Contains("目標路徑或槽位")) { }
                var restore=await Open();
                await restore.PreviewAsync(backup);
                Expect(restore.Result==null && SlotSnapshot.Open(root,0).Fingerprint==disk.Fingerprint,"預覽即還原");
                var backups=Directory.GetDirectories(baseline.BackupRoot).Order().ToArray();
                try
                {
                    File.AppendAllText(shared,"!");
                    await Submit(restore,"確認還原整槽");
                    Expect(restore.Result==null && Shows(restore,"已有更新") &&
                        Directory.GetDirectories(baseline.BackupRoot).Order().SequenceEqual(backups) &&
                        File.ReadAllBytes(Path.Combine(root,names[0])).SequenceEqual(disk.Data),"還原前外部變更仍還原或增加備份");
                }
                finally {File.WriteAllBytes(shared,saved);}
                await Submit(restore,"返回編輯");
                await restore.PreviewAsync(backup);
                await Submit(restore,"確認還原整槽");
                string prior=restore.Result?.BackupPath ?? throw new IOException("R11 還原前未備份");
                Expect(SlotSnapshot.ReadBackup(prior).Fingerprint==disk.Fingerprint && Shows(restore,"已還原並讀回核對"),
                    "還原前備份或回讀不符");
                await Submit(restore,"完成");
                await Ready();
                var restored=SlotSnapshot.Open(root,0);
                Expect(restored.Fingerprint==baseline.Fingerprint && restored.Data.SequenceEqual(baseline.Data),"還原後與原槽位元組不同");
                VerifyOthers();
                Console.WriteLine($"R11.b 通過 {field} 獨立寫回、備份、拒絕錯槽與還原前外部變更、還原前備份與六檔對照。");
            }
        }
        finally
        {
            foreach (Window dialog in owner.OwnedWindows.Cast<Window>().ToArray()) dialog.Close();
            owner.ClearDraft();
            owner.Close();
        }
    }
}
