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

/// <summary>一槽的主檔及三份配套資料。只有主檔會在既有存檔目錄內被替換。</summary>
internal sealed class SlotSnapshot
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

    private static byte[]? Read(string path, int limit)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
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

    private string Backup(string root, SlotSnapshot target)
    {
        root = Full(root);
        if (Inside(root, GameDataPath) || Inside(root, target.GameDataPath))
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
        var receipt = JsonSerializer.Deserialize<Receipt>(bytes);
        if (receipt is not { Version: 1, Slot: >= 0, Target.Length: > 0, Before.Length: 64, After.Length: 64 })
            throw new InvalidDataException("備份紀錄不完整或版本不支援。");
        SlotSnapshot original = Open(root, receipt.Slot);
        if (original.Fingerprint != receipt.Before) throw new InvalidDataException("備份內容已變動，無法安全還原。");
        return (original, receipt);
    }

    internal static SlotSnapshot ReadBackup(string backupPath) => LoadBackup(backupPath).Original;

    private void CheckReceipt(string backup, SlotSnapshot target)
    {
        var expected = new Receipt(1, Slot, target.GameDataPath, Fingerprint, target.Fingerprint);
        if (LoadBackup(backup).Info != expected)
            throw new IOException("備份在寫入前已變更，已停止寫入。");
    }

    // 跨程序序列化修改器的操作。Windows 檔案共享模式另阻止原地改寫，
    // 主檔允許原子更名，因此提交前及替換後仍需核對目錄中的實際內容。
    private SlotSnapshot Locked(Func<SlotSnapshot, SlotSnapshot> operation)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(GameDataPath.ToUpperInvariant())));
        using var mutex = new Mutex(false, @"Local\SailingEra-" + key);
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
                var share = index == 0 ? FileShare.Read | FileShare.Delete : FileShare.Read;
                handles.Add(new FileStream(Path.Combine(GameDataPath, names[index]), FileMode.Open, FileAccess.Read, share));
            }
            return operation(Open(GameDataPath, Slot));
        }
        finally
        {
            foreach (FileStream stream in handles) stream.Dispose();
            mutex.ReleaseMutex();
        }
    }

    internal SlotSnapshot Commit(byte[] candidate, string backupRoot, Action<byte[]> validate)
    {
        if (File.Exists(Path.Combine(GameDataPath, Manifest)))
            throw new IOException("這是備份資料夾，請在要還原的存檔槽位使用還原功能。");
        RejectLink(GameDataPath);
        RejectLink(Path.Combine(GameDataPath, "PlayerData"));
        RejectLink(Path.Combine(GameDataPath, names[0]));
        SlotSnapshot next = Candidate(GameDataPath, candidate, validate);
        return Locked(current =>
        {
            if (current.Fingerprint == next.Fingerprint) return current;
            if (current.Fingerprint != Fingerprint) throw new IOException(Conflict);
            string backup = Backup(backupRoot, next);
            string path = Path.Combine(GameDataPath, names[0]);
            string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
            string previous = temp + ".previous";
            try
            {
                WriteNew(temp, next.files[0]!);
                TestHook?.Invoke("BeforeReplace");
                byte[] staged = File.ReadAllBytes(temp);
                if (!staged.AsSpan().SequenceEqual(next.files[0])) throw new IOException("暫存檔核對失敗，已停止寫入。");
                validate(staged);
                CheckReceipt(backup, next);
                Verify();
                try
                {
                    File.Replace(temp, path, previous);
                    if (!File.ReadAllBytes(previous).AsSpan().SequenceEqual(files[0]))
                        throw new IOException($"替換時偵測到另一個版本，已保留在 {previous}");
                    File.Delete(previous);
                    TestHook?.Invoke("AfterReplace");
                    SlotSnapshot result = next.Verify(validate);
                    result.BackupPath = backup;
                    return result;
                }
                catch (Exception ex)
                {
                    throw new IOException($"無法確認替換結果，請先重新讀取並核對。備份位於 {backup}。{ex.Message}", ex);
                }
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        });
    }

    internal SlotSnapshot PreviewRestore(string backupPath)
    {
        var (original, info) = LoadBackup(backupPath);
        if (info.Slot != Slot || !GameDataPath.Equals(info.Target, Paths))
            throw new IOException("備份的目標路徑或槽位與目前選擇不符。");
        if (Fingerprint != info.After && Fingerprint != info.Before) throw new IOException(Conflict);
        // 配套資料必須仍是建立備份時的版本，毋須改寫跨槽共用的歷史。
        if (Candidate(GameDataPath, original.Data).Fingerprint != info.Before)
            throw new IOException(Conflict);
        return original;
    }

    internal SlotSnapshot Restore(string backupPath, string backupRoot, Action<byte[]> validate)
    {
        var original = PreviewRestore(backupPath);
        return Commit(original.Data, backupRoot, validate);
    }

    internal SlotSnapshot Export(string emptyGameDataPath, byte[] candidate, Action<byte[]> validate)
    {
        string destination = Full(emptyGameDataPath);
        string parent = Path.GetDirectoryName(destination) ?? throw new IOException("請指定獨立的副本資料夾。");
        if (Inside(destination, GameDataPath) || Inside(GameDataPath, destination))
            throw new IOException("副本位置不得與來源存檔目錄重疊。");
        SlotSnapshot next = Candidate(destination, candidate, validate);
        return Locked(current =>
        {
            if (current.Fingerprint != Fingerprint) throw new IOException(Conflict);
            bool emptyFolderExists = Directory.Exists(destination);
            if (emptyFolderExists) RejectLink(destination);
            if (emptyFolderExists && Directory.EnumerateFileSystemEntries(destination).Any())
            {
                if (File.Exists(Path.Combine(destination, names[0]))) return next.Verify(validate);
                throw new IOException("副本資料夾已有其他檔案，請選擇空白資料夾。");
            }
            string backup = Backup(Path.Combine(parent, "Backups"), next);
            string stage = Path.Combine(parent, $".{Guid.NewGuid():N}.tmp");
            try
            {
                next.CopyGroup(stage);
                TestHook?.Invoke("BeforeReplace");
                SlotSnapshot staged = Open(stage, Slot);
                if (staged.Fingerprint != next.Fingerprint) throw new IOException("副本內容有變，已停止匯出。");
                validate(staged.Data);
                CheckReceipt(backup, next);
                Verify();
                if (emptyFolderExists)
                {
                    RejectLink(destination);
                    Directory.Delete(destination, recursive: false);
                }
                Directory.Move(stage, destination);
                try
                {
                    TestHook?.Invoke("AfterReplace");
                    SlotSnapshot result = next.Verify(validate);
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
                if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            }
        });
    }
}
