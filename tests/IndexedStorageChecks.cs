using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal static class IndexedStorageChecks
{
    internal static void Run(string source,string work)
    {
        string parent=Directory.CreateDirectory(Path.Combine(work,"LevelIndex")).FullName;
        string root=Path.Combine(parent,"GameData"), backups=Path.Combine(parent,"Backups");
        foreach (string sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (string path in Directory.GetFiles(Path.Combine(source,sub)))
                File.Copy(path,Path.Combine(dir,Path.GetFileName(path)));
        }
        void Check(bool condition,string message)
        {
            if (!condition) throw new InvalidOperationException("主角等級同步驗收失敗，"+message);
        }
        void Reject(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { return; }
            throw new InvalidOperationException("未拒絕索引異常或中斷。");
        }
        for (int slot=0;slot<8;slot++)
        {
            var current=SlotSnapshot.Open(root,slot);
            var file=new SaveFile(current.Data,slot);
            int target=file.Level==1 ? 99 : 1;
            RoleChange[] changes=[new(RoleValue.Level,17,target)];
            var bytes=file.WithRoleChanges(file.Hero,changes,true);
            var history=current.UpdatedIndex(bytes);
            var raw=Packed.Inflate(current.History!,4<<20);
            var next=Packed.Inflate(history,4<<20);
            int length=BinaryPrimitives.ReadInt32LittleEndian(raw);
            int size=BinaryPrimitives.ReadInt32LittleEndian(next);
            string json=Encoding.UTF8.GetString(raw,4,length);
            string find=$"\"storageIndex\":{slot},\"selectedHeroId\":{file.Hero},\"mainHeroLevel\":";
            Check(Encoding.UTF8.GetString(next,4,size)==json.Replace(find+file.Level,find+target)
                && next.AsSpan(4+size).SequenceEqual(raw.AsSpan(4+length)),"共用資料或其他槽內容改變");
            var result=new SaveFile(bytes,slot);
            Check(result.Level==target && file.FleetExperience==result.FleetExperience &&
                file.ReadGrowth(file.Hero)==result.ReadGrowth(file.Hero),"升級獎勵或歷練異動");
            Reject(()=>SlotIndex.Read(current.History,result));
            Reject(()=>file.VerifyRoleChanges(bytes,file.Hero,changes));
            void Validate(byte[] data)=>file.VerifyRoleChanges(data,file.Hero,changes,true);
            if (slot==0)
            {
                // 只在獨立副本模擬等級超出本版定義的舊進度。修改後若無法還原，應先拒絕調級。
                var highMain=Packed.Inflate(current.Data,32<<20);
                var lowered=Packed.Inflate(bytes,32<<20);
                int at=Enumerable.Range(0,lowered.Length).Single(p=>highMain[p]!=lowered[p]);
                Check(highMain[at]==file.Level && lowered[at]==target,"模擬舊等級的欄位不符");
                highMain[at]=150;
                byte[] highJson=Encoding.UTF8.GetBytes(json.Replace(find+file.Level,find+150));
                var highHistory=new byte[raw.Length-length+highJson.Length];
                BinaryPrimitives.WriteInt32LittleEndian(highHistory,highJson.Length);
                highJson.CopyTo(highHistory,4);
                raw.AsSpan(4+length).CopyTo(highHistory.AsSpan(4+highJson.Length));
                string outside=Path.Combine(parent,"HighLevel","GameData");
                foreach (var dir in new[]{"PlayerData","PlayerDataHistory"})
                    Directory.CreateDirectory(Path.Combine(outside,dir));
                File.WriteAllBytes(Path.Combine(outside,"PlayerData","0"),Packed.Deflate(highMain));
                File.WriteAllBytes(Path.Combine(outside,"PlayerDataHistory","0"),Packed.Deflate(highHistory));
                var high=SlotSnapshot.Open(outside,0);
                var saved=new SaveFile(high.Data,0);
                Check(saved.Level==150 && new SlotRow(outside,0).Index!=null,"高等級舊進度應能正常查閱");
                Reject(()=>high.UpdatedIndex(saved.WithRoleChanges(saved.Hero,changes,true)));
                var different=saved.WithCoins(saved.Coins==1 ? 2 : 1);
                Check(high.UpdatedIndex(different).SequenceEqual(high.History!) &&
                    new SaveFile(different,0).Level==150,"非等級編輯誤改既有高值或共用索引");
                string broken=Directory.CreateDirectory(Path.Combine(parent,"CorruptReceipt")).FullName;
                File.WriteAllText(Path.Combine(broken,"manifest.json"),"{");
                Reject(()=>current.PreviewRestore(broken));
                var stale=(byte[])next.Clone();
                int other=Encoding.UTF8.GetString(next,4,size).IndexOf("\"totalGameMinutes\":",StringComparison.Ordinal);
                stale[4+other+"\"totalGameMinutes\":".Length]=(byte)'2';
                Reject(()=>current.CommitIndexed(bytes,Packed.Deflate(stale),backups,Validate));
                foreach (string point in new[]{"BeforeReplace","BetweenReplacements"})
                {
                    bool hit=false;
                    SlotSnapshot.TestHook=state=>{if(state==point){hit=true;throw new IOException("模擬中斷");}};
                    try { Reject(()=>current.CommitIndexed(bytes,history,backups,Validate)); }
                    finally { SlotSnapshot.TestHook=null; }
                    Check(hit && SlotSnapshot.Open(root,slot).Fingerprint==current.Fingerprint,point+" 中斷未復原");
                }
                foreach (string name in new[]{"PlayerData/0","index.after"})
                {
                    bool hit=false;
                    string folder=Path.Combine(parent,name=="index.after" ? "IndexTamper" : "BackupTamper");
                    SlotSnapshot.TestHook=state=>
                    {
                        if (state!="BetweenReplacements") return;
                        string path=Path.Combine(Directory.GetDirectories(folder).Single(),name);
                        Check(File.Exists(path),"找不到待測試的備份檔");
                        File.WriteAllBytes(path,[0]);
                        hit=true;
                    };
                    try { Reject(()=>current.CommitIndexed(bytes,history,folder,Validate)); }
                    finally { SlotSnapshot.TestHook=null; }
                    Check(hit && SlotSnapshot.Open(root,slot).Fingerprint==current.Fingerprint,
                        $"替換間備份 {name} 被改變仍同步或未復原主檔");
                }
                // 僅取此次交易在隔離目錄新建的暫存檔。外部程式可能在兩次替換間移走它，並在原路徑建立別的檔案。
                string tempFolder=Path.Combine(root,"PlayerData");
                string[] existing=Directory.GetFiles(tempFolder,"0.*.tmp.previous");
                string? previous=null;
                SlotSnapshot.TestHook=state=>
                {
                    if (state!="BetweenReplacements") return;
                    previous=Directory.GetFiles(tempFolder,"0.*.tmp.previous").Except(existing).Single();
                    Check(Guid.TryParseExact(Path.GetFileName(previous).Split('.')[1],"N",out _) &&
                        File.ReadAllBytes(previous).SequenceEqual(current.Data),"原主檔暫存路徑或資料不符");
                    File.Move(previous,previous+".external");
                    using var stream=new FileStream(previous,FileMode.CreateNew,FileAccess.Write);
                    stream.WriteByte(51);
                    throw new IOException("模擬原主檔暫存路徑被外部程式替換後中斷");
                };
                try { Reject(()=>current.CommitIndexed(bytes,history,backups,Validate)); }
                finally { SlotSnapshot.TestHook=null; }
                Check(previous!=null && SlotSnapshot.Open(root,slot).Fingerprint==current.Fingerprint &&
                    File.ReadAllBytes(previous+".external").SequenceEqual(current.Data) &&
                    File.ReadAllBytes(previous) is [51],"回滾不應信任外部替換檔，也不可刪除其他程式的檔案");
                string index=Path.Combine(root,"PlayerDataHistory","0");
                File.WriteAllBytes(index,Packed.Deflate(stale));
                Reject(()=>current.CommitIndexed(bytes,history,backups,Validate));
                Check(SlotSnapshot.Open(root,0).Data.SequenceEqual(current.Data),"索引衝突仍覆寫主檔");
                File.WriteAllBytes(index,current.History!);
            }
            var committed=current.CommitIndexed(bytes,history,backups,Validate);
            string backup=committed.BackupPath ?? throw new IOException("同步沒有整組備份。");
            Check(current.CommitIndexed(bytes,history,backups,Validate).BackupPath==null,"重試重複寫入");
            Check(Enumerable.Range(0,8).All(i=>new SlotRow(root,i).Index!=null),"重掃發現索引不符");
            if (slot==0)
            {
                string index=Path.Combine(root,"PlayerDataHistory","0");
                File.WriteAllBytes(index,current.History!);
                var interrupted=SlotSnapshot.Open(root,slot);
                Check(new SlotRow(root,slot).Index==null,"主檔已換而索引未換的測試條件");
                var recovered=interrupted.Restore(backup,backups,b=>Check(b.SequenceEqual(current.Data),"中斷還原"));
                Check(recovered.Fingerprint==current.Fingerprint,"重新開啟後未能復原");
                committed=current.CommitIndexed(bytes,history,backups,Validate);
            }
            var restored=committed.Restore(backup,backups,b=>Check(b.SequenceEqual(current.Data),"還原主檔"));
            Check(restored.Fingerprint==current.Fingerprint,"未還原兩份壓縮檔");
        }
        Console.WriteLine("通過八槽主角等級 1、99 雙向同步、既有高值、索引逐位元核對、損毀備份、衝突、替換中斷、重開及還原。");
        var sea=SlotSnapshot.Open(root,7);
        var sailing=new SaveFile(sea.Data,7);
        int same=WorldPorts.Ids.First(id=>WorldPorts.Locations[id].Sea==sailing.SeaArea);
        int across=WorldPorts.Ids.First(id=>WorldPorts.Locations[id].Sea!=sailing.SeaArea);
        Check(sea.UpdatedIndex(sailing.WithAnchorage(same)).SequenceEqual(sea.History!),"同區移動改了索引");
        var cross=sailing.WithAnchorage(across);
        Reject(()=>SlotIndex.Read(sea.History,new SaveFile(cross,7)));
        var paired=sea.Stage(cross,sea.UpdatedIndex(cross));
        var leveled=new SaveFile(cross,7).WithRoleChanges(sailing.Hero,[new(RoleValue.Level,17,7)],true);
        var both=paired.UpdatedIndex(leveled);
        Check(both.SequenceEqual(sea.UpdatedIndex(leveled)),"海域與等級順序影響索引");
        var after=sea.CommitIndexed(leveled,both,backups,b=>Check(b.SequenceEqual(leveled),"跨區並調級"));
        Check(new SlotRow(root,7) is { Index:not null, File.Level:7 } && new SlotRow(root,0).Index!=null,
            "目的海域與等級未同步");
        var undo=after.Restore(after.BackupPath!,backups,b=>Check(b.SequenceEqual(sea.Data),"跨區還原錯誤"));
        Check(undo.Fingerprint==sea.Fingerprint,"跨區與等級雙項還原");
        Console.WriteLine("通過同海域保留索引、跨海域同步、等級聯合寫回與還原。");
    }
}
