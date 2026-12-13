using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SailingEra;

internal sealed record SlotCopyPlan(int Source, int Destination, string? Backup=null, bool Interrupted=false)
{
    internal bool Undo => Backup!=null;
    public override string ToString() => !Undo ? $"複製到手動存檔 {Destination}" :
        $"{(Interrupted ? "復原中斷的複製" : "撤回複製")}　存檔 {Source} → 手動存檔 {Destination}";
}

internal sealed partial class SlotSnapshot
{
    private const string CopyManifest="slot-copy.json";
    private const string ClosedCopy="copy.closed";
    private sealed record CopyReceipt(int Destination,string Fingerprint);
    private sealed record CopyPair(SlotSnapshot Source,SlotSnapshot Copy)
    {
        internal SlotSnapshot Updated => Source.Pair(Source.Data,Copy.History!);
        internal SlotSnapshot Partial => Copy.Pair(Copy.Data,Source.History!);
    }
    internal string CopyBackups => Path.Combine(Game.Same(GameDataPath,Game.Local) ? Game.Backups :
        Path.GetDirectoryName(GameDataPath) is string parent ? Path.Combine(parent,"Backups") :
            throw new IOException("請選擇獨立的存檔資料夾。"),"SlotCopies");

    private void CheckCopyEnvironment()
    {
        if (Game.ReadOnlyReason(GameDataPath) is string reason) throw new IOException(reason);
        if (Game.Build()!=Game.Supported) throw new IOException($"未核對到 Steam Build {Game.Supported}。");
        if (Game.IsRunning()) throw new IOException("請先退出《風帆紀元》並等候 Steam 同步完成。");
        foreach (var path in new[] { GameDataPath, Path.Combine(GameDataPath,"PlayerData"),
            Path.Combine(GameDataPath,"PlayerDataHistory"),Path.Combine(GameDataPath,names[0]),
            Path.Combine(GameDataPath,names[2]) })
            RejectLink(path);
        for (var parent=Directory.GetParent(GameDataPath);parent!=null;parent=parent.Parent)
            RejectLink(parent.FullName);
        if (Directory.Exists(CopyBackups)) RejectLink(CopyBackups);
        if (Directory.GetParent(CopyBackups) is { Exists:true } backupParent) RejectLink(backupParent.FullName);
    }

    private bool VacantFiles(int slot)
    {
        var paths=Names(slot);
        return paths.Take(2).All(p=>!Path.Exists(Path.Combine(GameDataPath,p)));
    }

    // 只認本目錄的已驗證備份，從備份重算新檔及索引。索引可能還未換上，或已完成撤回的第一步。
    private CopyPair ReadCopyReceipt(string backup)
    {
        backup=Full(backup);
        if (!string.Equals(Path.GetDirectoryName(backup),CopyBackups,Paths))
            throw new IOException("複製備份路徑不符。");
        RejectLink(backup);
        if (Path.Exists(Path.Combine(backup,ClosedCopy))) throw new IOException("這次複製已撤回。");
        var (saved,info)=LoadBackup(backup);
        if (!Game.Same(info.Target,GameDataPath)) throw new IOException("複製的來源目錄不同。");
        var source=new SlotSnapshot(GameDataPath,saved.Slot,saved.files);
        var bytes=Read(Path.Combine(backup,CopyManifest),4096) ?? throw new InvalidDataException("找不到複製紀錄。");
        var receipt=JsonSerializer.Deserialize<CopyReceipt>(bytes) ?? throw new InvalidDataException("複製紀錄不完整。");
        var pair=new CopyPair(source,source.CopyCandidate(receipt.Destination));
        if (pair.Copy.Fingerprint!=receipt.Fingerprint || pair.Updated.Fingerprint!=info.After)
            throw new IOException("複製紀錄或索引備份已變動。");
        return pair;
    }

    private CopyPair CheckCopyPlan(SlotCopyPlan plan)
    {
        CheckCopyEnvironment();
        Verify();
        if (!plan.Undo)
        {
            if (plan.Source!=Slot || plan.Interrupted || !VacantFiles(plan.Destination))
                throw new IOException("目的槽已有主檔、舊檔或選取已變更。");
            return new(this,CopyCandidate(plan.Destination));
        }
        var pair=ReadCopyReceipt(plan.Backup!);
        if (plan.Source!=pair.Source.Slot || plan.Destination!=pair.Copy.Slot ||
            (Slot!=plan.Source && Slot!=plan.Destination)) throw new IOException("撤回的來源槽或目的槽不符。");
        pair.Source.CheckCopyEnvironment();
        pair.Copy.CheckCopyEnvironment();
        (plan.Interrupted ? pair.Source : pair.Updated).Verify();
        (plan.Interrupted ? pair.Partial : pair.Copy).Verify();
        return pair;
    }

    internal SlotCopyPlan[] SlotCopyOptions()
    {
        CheckCopyEnvironment();
        Verify();
        var plans=new List<SlotCopyPlan>();
        InvalidDataException? issue=null;
        try
        {
            foreach (var (id,entry) in CopyEntries(out _).OrderBy(p=>p.Key))
                if (entry.Vacant && VacantFiles(id)) plans.Add(new(Slot,id));
        }
        catch (InvalidDataException ex) when (Directory.Exists(CopyBackups))
        {
            // 中斷的副本主檔在索引中仍為空白。只允許走下方已核對的撤回入口。
            issue=ex;
        }
        if (Directory.Exists(CopyBackups))
        {
            foreach (string path in Directory.EnumerateDirectories(CopyBackups).OrderDescending())
            {
                if (!File.Exists(Path.Combine(path,CopyManifest)) || Path.Exists(Path.Combine(path,ClosedCopy))) continue;
                try
                {
                    var pair=ReadCopyReceipt(path);
                    if (Slot!=pair.Source.Slot && Slot!=pair.Copy.Slot) continue;
                    bool interrupted=History.AsSpan().SequenceEqual(pair.Source.History);
                    var plan=new SlotCopyPlan(pair.Source.Slot,pair.Copy.Slot,path,interrupted);
                    CheckCopyPlan(plan);
                    if (!plans.Any(p=>p.Undo && p.Destination==plan.Destination)) plans.Insert(0,plan);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
                {
                    // 舊備份、來源或複製槽已變更時，不提供可能移走玩家進度的選項。
                }
            }
        }
        if (issue!=null && plans.Count==0) throw new InvalidDataException(issue.Message,issue);
        return plans.ToArray();
    }

    internal SlotSnapshot PreviewSlotCopy(SlotCopyPlan plan)
    {
        var pair=CheckCopyPlan(plan);
        return plan.Undo ? pair.Source : pair.Copy;
    }

    internal SlotSnapshot ApplySlotCopy(SlotCopyPlan plan)
    {
        CheckCopyPlan(plan);
        return Locked(_ =>
        {
            var pair=CheckCopyPlan(plan);
            using var sourceLock=new FileStream(pair.Source.CopyMain,FileMode.Open,FileAccess.Read,FileShare.Read);
            return plan.Undo ? UndoSlotCopy(plan,pair) : CreateSlotCopy(plan,pair);
        },replaceIndex:true);
    }

    private string CopyMain => Path.Combine(GameDataPath,names[0]);
    private string CopyIndex => Path.Combine(GameDataPath,names[2]);

    private static void CleanCopyStage(string stage,byte[] expected)
    {
        if (!Path.Exists(stage)) return;
        RejectLink(stage);
        if (Read(stage,64<<20) is not byte[] actual || !actual.AsSpan().SequenceEqual(expected))
            throw new IOException($"暫存檔已被其他程式變更，已保留於 {stage}。");
        File.Delete(stage);
    }

    private void ReplaceCopyIndex(byte[] next, string backup)
    {
        string stage=CopyIndex+$".{Guid.NewGuid():N}.tmp";
        string previous=Path.Combine(backup,$"replaced-{Guid.NewGuid():N}.index");
        bool staged=false;
        try
        {
            WriteNew(stage,next);
            staged=true;
            if (!File.ReadAllBytes(stage).AsSpan().SequenceEqual(next)) throw new IOException("暫存索引核對失敗。");
            CheckCopyEnvironment();
            Verify();
            RejectLink(backup);
            RejectLink(stage);
            if (Path.Exists(previous)) throw new IOException("索引備份位置已被占用。");
            File.Replace(stage,CopyIndex,previous);
            staged=false;
            if (!File.ReadAllBytes(previous).AsSpan().SequenceEqual(History))
                throw new IOException($"替換時索引已變動，原版本保留於 {previous}。");
        }
        finally { if (staged) CleanCopyStage(stage,next); }
    }

    private void ArchiveCopy(string backup)
    {
        string archive=Path.Combine(backup,$"withdrawn-{Slot}-{Guid.NewGuid():N}");
        CheckCopyEnvironment();
        Verify();
        RejectLink(backup);
        if (Path.Exists(archive)) throw new IOException("副本移出位置已被占用。");
        File.Move(CopyMain,archive);
        if (!File.ReadAllBytes(archive).AsSpan().SequenceEqual(Data))
        {
            if (!Path.Exists(CopyMain)) File.Move(archive,CopyMain);
            throw new IOException($"複製檔移動時已變更，請核對主檔與 {archive}。");
        }
    }

    private SlotSnapshot CreateSlotCopy(SlotCopyPlan plan, CopyPair pair)
    {
        string backup=Backup(CopyBackups,pair.Updated);
        var copy=pair.Copy;
        var receipt=new CopyReceipt(copy.Slot,copy.Fingerprint);
        WriteNew(Path.Combine(backup,CopyManifest),JsonSerializer.SerializeToUtf8Bytes(receipt));
        string stage=copy.CopyMain+$".{Guid.NewGuid():N}.tmp";
        bool staged=false, moved=false;
        try
        {
            WriteNew(stage,copy.Data);
            staged=true;
            TestHook?.Invoke("BeforeReplace");
            if (ReadCopyReceipt(backup).Copy.Fingerprint!=copy.Fingerprint)
                throw new IOException("暫存主檔或複製備份不符。");
            CheckReceipt(backup,pair.Updated);
            CheckCopyPlan(plan);
            RejectLink(stage);
            if (Read(stage,64<<20) is not byte[] actual || !actual.AsSpan().SequenceEqual(copy.Data))
                throw new IOException("暫存主檔已改變。");
            File.Move(stage,copy.CopyMain);
            moved=true;
            staged=false;
            TestHook?.Invoke("BetweenReplacements");
            using var copyLock=new FileStream(copy.CopyMain,FileMode.Open,FileAccess.Read,FileShare.Read);
            pair.Partial.Verify();
            CheckReceipt(backup,pair.Updated);
            if (ReadCopyReceipt(backup).Copy.Fingerprint!=copy.Fingerprint) throw new IOException(Conflict);
            ReplaceCopyIndex(copy.History!,backup);
            TestHook?.Invoke("AfterReplace");
            pair.Updated.Verify();
            var result=copy.Verify();
            SlotIndex.Read(result.History,new SaveFile(result.Data,result.Slot));
            result.BackupPath=backup;
            return result;
        }
        catch (Exception ex) when (moved)
        {
            try
            {
                // 尚未替換索引且主檔仍完全相符，才可移往備份。其他狀態保留現場供下次核對。
                Verify();
                pair.Partial.ArchiveCopy(backup);
                WriteNew(Path.Combine(backup,ClosedCopy),[]);
            }
            catch (Exception rollback)
            {
                throw new IOException($"複製中斷，請重掃後從「複製存檔」核對撤回選項。備份 {backup}。{rollback.Message}",ex);
            }
            throw new IOException($"複製中斷，已保留副本至 {backup}。{ex.Message}",ex);
        }
        finally
        {
            if (!moved) WriteNew(Path.Combine(backup,ClosedCopy),[]);
            if (staged) CleanCopyStage(stage,copy.Data);
        }
    }

    private SlotSnapshot UndoSlotCopy(SlotCopyPlan plan, CopyPair pair)
    {
        var current=plan.Interrupted ? pair.Partial : pair.Copy;
        string backup=current.Backup(CopyBackups,current);
        try
        {
            TestHook?.Invoke("BeforeReplace");
            current.CheckReceipt(backup,current);
            CheckCopyPlan(plan);
            if (!plan.Interrupted) current.ReplaceCopyIndex(pair.Source.History!,backup);
            TestHook?.Invoke("BetweenReplacements");
            current.CheckReceipt(backup,current);
            pair.Source.Verify();
            pair.Partial.ArchiveCopy(backup);
            WriteNew(Path.Combine(plan.Backup!,ClosedCopy),[]);
            TestHook?.Invoke("AfterReplace");
            var result=pair.Source.Verify();
            if (!VacantFiles(plan.Destination)) throw new IOException(Conflict);
            result.BackupPath=backup;
            return result;
        }
        catch (Exception ex)
        {
            throw new IOException($"撤回中斷，請重新核對來源、複製槽與備份 {backup}。{ex.Message}",ex);
        }
    }
}
