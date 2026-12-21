using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace SailingEra;

internal sealed class SlotWriteException(string backup,string message,Exception inner):IOException(message,inner)
{
    internal string Backup { get; }=backup;
}

/// <summary>一槽的主檔及三份配套資料。一般編輯只改主檔，調級與跨海域另核對共用索引。</summary>
internal sealed partial class SlotSnapshot
{
    private const string Manifest = "manifest.json";
    private const string Conflict = "存檔或共用索引已有更新，這次未寫入。請重新讀取，核對槽位及預覽內容後再儲存。";
    private static readonly StringComparison Paths = StringComparison.OrdinalIgnoreCase;
    private readonly byte[]?[] files;
    private readonly string[] names;
    private sealed record Receipt(int Version, int Slot, string Target, string Before, string After);

    internal static Action<string>? TestHook { get; set; }
    internal string GameDataPath { get; }
    internal int Slot { get; }
    internal byte[] Data => (byte[])files[0]!.Clone();
    internal byte[]? History => (byte[]?)files[2]?.Clone();
    internal string Fingerprint { get; }
    internal string? BackupPath { get; private set; }
    internal string BackupRoot => Game.Same(GameDataPath,Game.Local) ? Game.Backups :
        Path.Combine(Path.GetDirectoryName(GameDataPath) ?? Game.Backups,"Backups");

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static string[] Names(int slot)
    {
        string main = Path.Combine("PlayerData", slot.ToString(CultureInfo.InvariantCulture));
        string history = Path.Combine("PlayerDataHistory", "0");
        return new[] { main, main + ".old", history, history + ".old" };
    }

    private SlotSnapshot(string root, int slot, byte[]?[] group)
    {
        GameDataPath = root;
        Slot = slot;
        names = Names(slot);
        files = group;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (byte[]? content in files)
        {
            // 固定順序並明確區分「缺檔」與「空檔」。
            hash.AppendData(new byte[] { (byte)(content == null ? 0 : 1) });
            if (content != null) hash.AppendData(SHA256.HashData(content));
        }
        Fingerprint = Convert.ToHexString(hash.GetHashAndReset());
    }

    private static FileStream OpenForRead(string path, FileShare share)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, share); }
        // Windows 共用與鎖定違規。保留其他 I/O 錯誤的原始原因。
        catch (IOException ex) when (ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
        {
            throw new IOException($"檔案「{Path.GetFileName(Path.GetDirectoryName(path))}/{Path.GetFileName(path)}」正被占用。請等存檔或同步完成後再核對。", ex);
        }
    }

    private static byte[]? Read(string path, int limit)
    {
        try
        {
            using var stream = OpenForRead(path, FileShare.Read);
            if (stream.Length > limit) throw new InvalidDataException($"檔案大小超出支援範圍：{path}");
            var result = new byte[(int)stream.Length];
            stream.ReadExactly(result);
            return result;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static SlotSnapshot Open(string gameDataPath, int slot)
    {
        if (slot < 0) throw new ArgumentOutOfRangeException(nameof(slot));
        string root = Full(gameDataPath);
        string[] paths = Names(slot);
        var group = paths.Select(path => Read(Path.Combine(root, path), 64 * 1024 * 1024)).ToArray();
        if (group[0] == null) throw new FileNotFoundException($"找不到槽位 {slot} 的主檔。", Path.Combine(root, paths[0]));
        return new SlotSnapshot(root, slot, group);
    }

    private SlotSnapshot Candidate(string root, byte[] data, Action<byte[]>? validate = null)
    {
        var group = (byte[]?[])files.Clone();
        group[0] = (byte[])data.Clone();
        var result = new SlotSnapshot(root, Slot, group);
        validate?.Invoke(result.Data);
        return result;
    }

    internal SlotSnapshot Stage(byte[] data,byte[]? history)
    {
        if (history==null) throw new InvalidDataException("草稿缺少共用索引。");
        if (!history.AsSpan().SequenceEqual(History)) VerifyIndex(data,history);
        return Pair(data,history);
    }

    private SlotSnapshot Verify(Action<byte[]>? validate = null)
    {
        SlotSnapshot disk = Open(GameDataPath, Slot);
        if (disk.Fingerprint != Fingerprint) throw new IOException(Conflict);
        validate?.Invoke(disk.Data);
        return disk;
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private void CopyGroup(string root)
    {
        for (int index = 0; index < names.Length; index++)
        {
            if (files[index] is not byte[] bytes) continue;
            string path = Path.Combine(root, names[index]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteNew(path, bytes);
        }
        if (Open(root, Slot).Fingerprint != Fingerprint)
            throw new IOException("副本與來源內容不一致，已停止寫入。");
    }

    private static bool Inside(string path, string root) =>
        path.Equals(root, Paths) || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, Paths);

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"無法確認連結的寫入位置，請選擇實際存檔目錄。{path}");
    }

    private static void CheckWriteFolder(string path)
    {
        string folder=Path.EndsInDirectorySeparator(path) ? path : path+Path.DirectorySeparatorChar;
        if (Game.ReadOnlyReason(folder) is string issue) throw new IOException(issue);
        for (var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
            if (Path.Exists(dir.FullName)) RejectLink(dir.FullName);
    }

    private static void CheckReplacement(string path,string stage,string previous)
    {
        CheckWriteFolder(Path.GetDirectoryName(path)!);
        RejectLink(path);
        RejectLink(stage);
        if (Path.Exists(previous)) throw new IOException($"替換時的原檔保留位置已被占用，已停止寫入。{previous}");
    }

    private string Backup(string root, SlotSnapshot target)
    {
        root = Full(root);
        CheckWriteFolder(root);
        if (Inside(root, GameDataPath) || Inside(root, target.GameDataPath) || Inside(root, Game.Local))
            throw new IOException("備份資料夾須位於存檔目錄之外。");

        TestHook?.Invoke("BeforeBackup");
        string folder = Path.Combine(root, $"{DateTime.Now:yyyyMMdd-HHmmss}-slot{Slot}-{Guid.NewGuid():N}");
        CopyGroup(folder);
        var receipt = new Receipt(1, Slot, target.GameDataPath, Fingerprint, target.Fingerprint);
        WriteNew(Path.Combine(folder, Manifest), JsonSerializer.SerializeToUtf8Bytes(receipt));
        if (LoadBackup(folder).Info != receipt)
            throw new IOException("備份紀錄讀回核對失敗，已停止寫入。");
        return folder;
    }

    private static (SlotSnapshot Original, Receipt Info) LoadBackup(string path)
    {
        string root = Full(path);
        byte[] bytes = Read(Path.Combine(root, Manifest), 32768) ?? throw new InvalidDataException("找不到備份紀錄 manifest.json。");
        Receipt? receipt;
        try { receipt = JsonSerializer.Deserialize<Receipt>(bytes); }
        catch (JsonException ex) { throw new InvalidDataException("備份紀錄格式錯誤。",ex); }
        if (receipt is not { Version: 1, Slot: >= 0, Target.Length: > 0, Before.Length: 64, After.Length: 64 })
            throw new InvalidDataException("備份紀錄不完整或版本不支援。");
        SlotSnapshot original = Open(root, receipt.Slot);
        if (original.Fingerprint != receipt.Before) throw new InvalidDataException("備份內容已變動，無法安全還原。");
        return (original, receipt);
    }

    internal static SlotSnapshot ReadBackup(string backupPath) => LoadBackup(backupPath).Original;

    internal sealed record BackupRecord(string Path,string Time,string Status)
    {
        internal string? Before { get; init; }
        internal string? After { get; init; }
        public override string ToString() => $"{Time}　·　{Status}";
    }

    internal IEnumerable<BackupRecord> BackupRecords()
    {
        if (!Directory.Exists(BackupRoot)) yield break;
        foreach (var path in Directory.EnumerateDirectories(BackupRoot,$"*-slot{Slot}-*").OrderDescending())
        {
            string status;
            Receipt? receipt=null;
            try
            {
                RejectLink(path);
                var data=Read(Path.Combine(path,Manifest),32768);
                if (data==null) continue;
                var info=JsonSerializer.Deserialize<Receipt>(data);
                if (info is not { Version:1, Target.Length:>0 } || info.Slot!=Slot ||
                    !GameDataPath.Equals(info.Target,Paths)) continue;
                receipt=info;
                status=Fingerprint==info.Before ? "已是備份原狀" : Fingerprint==info.After ? "可核對還原" :
                    File.Exists(Path.Combine(path,IndexReceipt)) ? "待核對同步狀態" : "與目前版本不同";
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                status="無法讀取備份紀錄";
            }
            string name=Path.GetFileName(path);
            string label=name.Length>=15 && DateTime.TryParseExact(name[..15],"yyyyMMdd-HHmmss",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)
                ? time.ToString("yyyy/MM/dd HH:mm:ss",CultureInfo.InvariantCulture)+"　"+name[^6..] : name;
            yield return new(path,label,status) { Before=receipt?.Before,After=receipt?.After };
        }
    }

    private void CheckReceipt(string backup, SlotSnapshot target)
    {
        var expected = new Receipt(1, Slot, target.GameDataPath, Fingerprint, target.Fingerprint);
        if (LoadBackup(backup).Info != expected)
            throw new IOException("備份在寫入前已變更，已停止寫入。");
    }

    // 跨程序序列化修改器的操作。Windows 檔案共享模式另阻止原地改寫，
    // 主檔允許原子更名，因此提交前及替換後仍需核對目錄中的實際內容。
    private string RootKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(GameDataPath.ToUpperInvariant())));

    private SlotSnapshot Locked(Func<SlotSnapshot, SlotSnapshot> operation, bool replaceIndex = false)
    {
        using var mutex = new Mutex(false, @"Local\SailingEra-" + RootKey);
        try
        {
            if (!mutex.WaitOne(0)) throw new IOException("其他視窗正在處理這個存檔，請稍後再試。");
        }
        catch (AbandonedMutexException) { /* 已取得鎖，以下仍會重新讀取磁碟。 */ }

        var handles = new List<FileStream>();
        try
        {
            for (int index = 0; index < names.Length; index++)
            {
                if (files[index] == null) continue;
                var share = index == 0 || replaceIndex && index == 2 ? FileShare.Read | FileShare.Delete : FileShare.Read;
                handles.Add(OpenForRead(Path.Combine(GameDataPath, names[index]), share));
            }
            return operation(Open(GameDataPath, Slot));
        }
        finally
        {
            foreach (FileStream stream in handles) stream.Dispose();
            mutex.ReleaseMutex();
        }
    }

    // 單項無草稿。替換前持久記錄本次收據，重開編輯器仍需能驗證原狀或結果。
    private sealed record SingleReceipt(string Folder,string Previous,Receipt Expected);
    private string PendingSingle=>Path.Combine(BackupRoot,$"world-{RootKey}-{Slot}.pending");

    internal void CheckSingle() => VerifySingle();

    // 試算只查證。結案時沿用同一把鎖，避免移除其他視窗新建的收據。
    internal void ResolveSingle(string backup) => Locked(current =>
    {
        if (current.Fingerprint!=Fingerprint) throw new IOException(Conflict);
        current.VerifySingle(resolve:true,backup);
        return current;
    });

    private void VerifySingle(bool resolve=false,string? expectedBackup=null)
    {
        try
        {
            var bytes=Read(PendingSingle,32768);
            if (bytes==null)
            {
                if (expectedBackup!=null) throw new IOException();
                return;
            }
            RejectLink(PendingSingle);
            var marker=JsonSerializer.Deserialize<SingleReceipt>(bytes);
            if (marker is not {Expected:{ } saved, Folder.Length:>0,Previous.Length:>0} ||
                saved.Slot!=Slot || !Game.Same(saved.Target,GameDataPath) ||
                Fingerprint!=saved.Before && Fingerprint!=saved.After ||
                !Guid.TryParseExact(marker.Previous,"N",out _) ||
                Path.Exists(Path.Combine(GameDataPath,"PlayerData",$".{marker.Previous}.tmp.previous")))
                throw new IOException();
            var backup=BackupRecords().FirstOrDefault(r=>Path.GetFileName(r.Path)==marker.Folder);
            if (backup==null || expectedBackup!=null && !Game.Same(backup.Path,expectedBackup) ||
                LoadBackup(backup.Path).Info!=saved) throw new IOException();
            if (resolve)
            {
                CheckWriteFolder(BackupRoot);
                Verify();
                File.Delete(PendingSingle);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            throw new IOException($"單項交易未查明，禁止重送。請核對存檔 {Slot}、備份收據及保留的外部版本。",e);
        }
    }

    internal SlotSnapshot Commit(byte[] candidate, string backupRoot, Action<byte[]> validate,bool single=false)
    {
        CheckWriteFolder(GameDataPath);
        RejectLink(Path.Combine(GameDataPath, "PlayerData"));
        RejectLink(Path.Combine(GameDataPath, names[0]));
        SlotSnapshot next = Candidate(GameDataPath, candidate, validate);
        return Locked(current =>
        {
            if (current.Fingerprint == next.Fingerprint) return current;
            if (current.Fingerprint != Fingerprint) throw new IOException(Conflict);
            current.VerifySingle(resolve:true);
            string backup = Backup(backupRoot, next);
            string path = Path.Combine(GameDataPath, names[0]);
            string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
            string previous = temp + ".previous";
            bool stagedHere=false;
            try
            {
                WriteNew(temp, next.files[0]!);
                stagedHere=true;
                TestHook?.Invoke("BeforeReplace");
                byte[] staged = File.ReadAllBytes(temp);
                if (!staged.AsSpan().SequenceEqual(next.files[0])) throw new IOException("暫存檔核對失敗，已停止寫入。");
                validate(staged);
                CheckReceipt(backup, next);
                Verify();
                CheckReplacement(path,temp,previous);
                if (single)
                {
                    var receipt=new Receipt(1,Slot,GameDataPath,Fingerprint,next.Fingerprint);
                    WriteNew(PendingSingle,JsonSerializer.SerializeToUtf8Bytes(new SingleReceipt(
                        Path.GetFileName(backup),Path.GetFileName(temp).Substring(1,32),receipt)));
                }
                try
                {
                    if (single) TestHook?.Invoke("SingleReplace");
                    File.Replace(temp, path, previous);
                    stagedHere=false;
                    if (!File.ReadAllBytes(previous).AsSpan().SequenceEqual(files[0]))
                        throw new IOException($"替換時偵測到另一個版本，已保留在 {previous}");
                    File.Delete(previous);
                    TestHook?.Invoke("AfterReplace");
                    SlotSnapshot result = next.Verify(validate);
                    if (single)
                    {
                        CheckReceipt(backup,next);
                        File.Delete(PendingSingle);
                    }
                    result.BackupPath = backup;
                    return result;
                }
                catch (Exception ex)
                {
                    throw new SlotWriteException(backup,$"無法確認替換結果，請先重新讀取並核對。備份位於 {backup}。{ex.Message}", ex);
                }
            }
            finally
            {
                if (stagedHere) CleanCopyStage(temp,next.files[0]!);
            }
        });
    }

    internal SlotSnapshot PreviewRestore(string backupPath)
    {
        var (original, info) = LoadBackup(backupPath);
        if (info.Slot != Slot || !GameDataPath.Equals(info.Target, Paths))
            throw new IOException("備份的目標路徑或槽位與目前選擇不符。");
        if (Fingerprint != info.After && Fingerprint != info.Before)
        {
            // 中斷在主檔已替換、索引尚未替換時，只允許還原這筆交易的原主檔。
            var staged = Read(Path.Combine(backupPath,IndexReceipt),4 << 20);
            if (staged == null || Pair(Data,staged).Fingerprint != info.After ||
                Candidate(GameDataPath,original.Data).Fingerprint != info.Before) throw new IOException(Conflict);
            original.VerifyIndex(Data,staged);
        }
        if (Candidate(GameDataPath, original.Data).Fingerprint != info.Before)
        {
            if (original.History == null || Pair(original.Data,original.History).Fingerprint != info.Before)
                throw new IOException(Conflict);
            VerifyIndex(original.Data,original.History);
        }
        return original;
    }

    internal SlotSnapshot Restore(string backupPath, string backupRoot, Action<byte[]> validate)
    {
        var original = PreviewRestore(backupPath);
        if (!original.History.AsSpan().SequenceEqual(History))
            return CommitIndexed(original.Data,original.History!,backupRoot,validate);
        return Commit(original.Data, backupRoot, validate);
    }

    // Open 只讀本槽的四個已知路徑。匯出前另查完整目錄，避免夾帶或清除其他程式放入的檔案。
    private SlotSnapshot CheckExportStage(string stage)
    {
        CheckWriteFolder(stage);
        var expected=names.Where((_,i)=>files[i]!=null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders=expected.Select(name=>Path.GetDirectoryName(name)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in Directory.EnumerateFileSystemEntries(stage))
        {
            RejectLink(directory);
            if (!folders.Remove(Path.GetFileName(directory)) || !Directory.Exists(directory))
                throw new IOException($"副本夾帶未預期的項目，已保留在 {stage}。");
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                RejectLink(entry);
                if (!expected.Remove(Path.GetRelativePath(stage,entry)) || !File.Exists(entry))
                    throw new IOException($"副本夾帶未預期的項目，已保留在 {stage}。");
            }
        }
        if (folders.Count!=0 || expected.Count!=0)
            throw new IOException($"副本內容有變，已停止匯出並保留在 {stage}。");
        var result=Open(stage,Slot);
        if (result.Fingerprint!=Fingerprint) throw new IOException($"副本內容有變，已保留在 {stage}。");
        return result;
    }

    private void CleanExportStage(string stage)
    {
        CheckExportStage(stage);
        for (int i=0;i<names.Length;i++)
            if (files[i] is byte[] content) CleanCopyStage(Path.Combine(stage,names[i]),content);
        foreach (var directory in names.Where((_,i)=>files[i]!=null).Select(Path.GetDirectoryName).Distinct())
            Directory.Delete(Path.Combine(stage,directory!),recursive:false);
        Directory.Delete(stage,recursive:false);
    }

    internal SlotSnapshot Export(string emptyGameDataPath, byte[] candidate, Action<byte[]> validate)
    {
        string destination = Full(emptyGameDataPath);
        string parent = Path.GetDirectoryName(destination) ?? throw new IOException("請指定獨立的副本資料夾。");
        CheckWriteFolder(destination);
        if (Inside(destination, GameDataPath) || Inside(GameDataPath, destination) || Inside(destination,Game.Local))
            throw new IOException("副本位置不得與來源存檔目錄重疊。");
        SlotSnapshot next = Candidate(destination, candidate, validate);
        return Locked(current =>
        {
            if (current.Fingerprint != Fingerprint) throw new IOException(Conflict);
            bool emptyFolderExists = Directory.Exists(destination);
            if (emptyFolderExists) RejectLink(destination);
            if (emptyFolderExists && Directory.EnumerateFileSystemEntries(destination).Any())
            {
                if (File.Exists(Path.Combine(destination, names[0])))
                {
                    var prior=next.CheckExportStage(destination);
                    validate(prior.Data);
                    return prior;
                }
                throw new IOException("副本資料夾已有其他檔案，請選擇空白資料夾。");
            }
            string backup = Backup(Path.Combine(parent, "Backups"), next);
            string stage = Path.Combine(parent, $".{Guid.NewGuid():N}.tmp");
            bool stagedHere=false;
            try
            {
                next.CopyGroup(stage);
                stagedHere=true;
                TestHook?.Invoke("BeforeReplace");
                CheckReceipt(backup, next);
                Verify();
                CheckWriteFolder(destination);
                validate(next.CheckExportStage(stage).Data);
                if (emptyFolderExists)
                {
                    RejectLink(destination);
                    Directory.Delete(destination, recursive: false);
                }
                Directory.Move(stage, destination);
                stagedHere=false;
                try
                {
                    TestHook?.Invoke("AfterReplace");
                    SlotSnapshot result = next.CheckExportStage(destination);
                    validate(result.Data);
                    result.BackupPath = backup;
                    return result;
                }
                catch (Exception ex)
                {
                    throw new IOException($"已建立副本 {destination}，尚未通過讀回核對。備份位於 {backup}。{ex.Message}", ex);
                }
            }
            finally
            {
                if (stagedHere && Directory.Exists(stage)) next.CleanExportStage(stage);
            }
        });
    }
}
