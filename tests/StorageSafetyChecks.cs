using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class StorageSafetyChecks
{
    // 每個中斷點使用獨立路徑。標記由模擬外部程式以 CreateNew 建立，不能覆蓋或收進副本。
    internal static void Run(string source,string work)
    {
        const int slot=2;
        string parent=Path.Combine(work,"StorageSafety");
        string[] members=["PlayerData/2","PlayerData/2.old","PlayerDataHistory/0","PlayerDataHistory/0.old"];
        var failures=new List<string>();
        var file=new SaveFile(SlotSnapshot.Open(source,slot).Data,slot);
        long coins=file.Coins==1 ? 2 : 1;
        byte[] changed=file.WithCoins(coins);
        RoleChange[] levels=[new(RoleValue.Level,17,file.Level==1 ? 2 : 1)];
        var leveled=file.WithRoleChanges(file.Hero,levels,true);
        void Verify(byte[] bytes)=>file.Verify(bytes,coins);
        void VerifyLevel(byte[] bytes)=>file.VerifyRoleChanges(bytes,file.Hero,levels,true);
        SlotSnapshot Copy(string name)
        {
            string root=Path.Combine(parent,name,"GameData");
            foreach (string relative in members)
            {
                string target=Path.Combine(root,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(source,relative),target);
            }
            return SlotSnapshot.Open(root,slot);
        }
        void Require(bool ok,string reason)
        {
            if (!ok) failures.Add(reason);
        }
        static bool Refused(Action operation)
        {
            try { operation(); }
            catch (IOException) { return true; }
            return false;
        }
        static void Place(string path)
        {
            using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            stream.WriteByte(51);
        }
        static bool Marker(string path)=>File.Exists(path) && File.ReadAllBytes(path) is [51];
        static bool Same(SlotSnapshot before)=>SlotSnapshot.Open(before.GameDataPath,slot).Fingerprint==before.Fingerprint;

        var active=Copy("ActiveGame");
        const FileShare shared=FileShare.ReadWrite|FileShare.Delete;
        foreach (string relative in members)
        {
            using (new FileStream(Path.Combine(active.GameDataPath,relative),FileMode.Open,FileAccess.Write,shared))
                Require(Refused(()=>active.Commit(changed,active.BackupRoot,Verify)) && !Directory.Exists(active.BackupRoot),
                    "寫入中的檔案未攔截 "+relative);
            Require(Same(active),"外部寫入期間變更存檔 "+relative);
        }
        using (new FileStream(Path.Combine(active.GameDataPath,"PlayerData/2"),FileMode.Open,FileAccess.Read,shared))
        {
            var updated=active.Commit(changed,active.BackupRoot,Verify);
            Require(updated.Data.AsSpan().SequenceEqual(changed) && Same(updated),"允許替換的讀取中存檔未寫回");
            updated.Restore(updated.BackupPath!,active.BackupRoot,bytes=>file.Verify(bytes,file.Coins));
            Require(Same(active),"解除占用後重試及還原");
        }

        var clean=Copy("Export");
        string cloud=Path.Combine(parent,"userdata","sample","remote");
        Require(Refused(()=>clean.Export(Path.Combine(cloud,"GameData"),changed,Verify)) && !Directory.Exists(cloud),
            "匯出至雲端快取");
        Require(Refused(()=>clean.Commit(changed,Path.Combine(cloud,"Backups"),Verify)) && Same(clean),"雲端備份位置");
        foreach (bool index in new[] {false,true})
        {
            var target=Copy(Path.Combine("userdata",index ? "Index" : "Single"));
            var backups=Path.Combine(parent,"CloudBackups");
            bool stopped=Refused(()=>
            {
                if (index) target.CommitIndexed(leveled,target.UpdatedIndex(leveled),backups,VerifyLevel);
                else target.Commit(changed,backups,Verify);
            });
            Require(stopped && Same(target) && !Directory.Exists(backups),index ? "雲端同步寫入" : "雲端主檔寫入");
        }

        foreach (string mode in new[] {"Stage","Previous","IndexMainPrevious","IndexPrevious"})
        {
            var selected=Copy(mode);
            string external="";
            bool index=mode.StartsWith("Index",StringComparison.Ordinal);
            bool second=mode=="IndexPrevious";
            SlotSnapshot.TestHook=step=>
            {
                if (step!=(second ? "BetweenReplacements" : "BeforeReplace")) return;
                string folder=Path.Combine(selected.GameDataPath,second ? "PlayerDataHistory" : "PlayerData");
                string temp=Directory.GetFiles(folder,"*.tmp").Single();
                external=mode=="Stage" ? temp : temp+".previous";
                if (mode=="Stage") File.Move(temp,temp+".original");
                Place(external);
            };
            try
            {
                bool stopped=Refused(()=>
                {
                    if (index) selected.CommitIndexed(leveled,selected.UpdatedIndex(leveled),selected.BackupRoot,VerifyLevel);
                    else selected.Commit(changed,selected.BackupRoot,Verify);
                });
                Require(stopped && Marker(external) && Same(selected),"外部暫存檔被刪除或覆蓋 "+mode);
            }
            finally { SlotSnapshot.TestHook=null; }
        }
        foreach (string mode in new[] {"Cancelled","Interrupted","Extra"})
        {
            var start=Copy(mode);
            string folder=Path.Combine(start.GameDataPath,"..","Output");
            string destination=Path.Combine(folder,"GameData");
            string external="";
            SlotSnapshot.TestHook=step=>
            {
                if (step!="BeforeReplace") return;
                var stage=Directory.GetDirectories(folder,"*.tmp").Single();
                if (mode=="Cancelled") throw new IOException("模擬匯出中斷");
                external=Path.Combine(stage,"PlayerData","external");
                Place(external);
                if (mode=="Interrupted") throw new IOException("模擬外部檔案出現後中斷");
            };
            try
            {
                bool stopped=Refused(()=>start.Export(destination,changed,Verify));
                bool safe=mode=="Cancelled" ? !Directory.GetDirectories(folder,"*.tmp").Any() : Marker(external);
                Require(stopped && safe && !Directory.Exists(destination) && Same(start),"匯出暫存清理 "+mode);
            }
            finally { SlotSnapshot.TestHook=null; }
        }
        if (failures.Count>0) throw new InvalidOperationException("寫入保護驗收失敗，"+string.Join("、",failures));
        Console.WriteLine("通過四檔寫入占用攔截、共享讀取時寫回與還原、雲端位置攔截、主檔與索引暫存保護、匯出中斷與外部檔案保留。");
    }
}
