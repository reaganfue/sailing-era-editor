using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class Checks
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException("驗收失敗，" + reason);
    }

    private static void Reject<T>(Action action, string reason) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("未攔截異常，" + reason);
    }

    private static byte[] Unpack(byte[] data) => Packed.Inflate(data, 32 * 1024 * 1024);

    // 獨立走訪樣本的貨幣清單，不依賴編輯器回報的位置來判斷修改是否正確。
    private static int CoinField(byte[] bytes)
    {
        int Number(int p) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(p));
        int Follow(int p) => p + Number(p);
        int Field(int table, int n) => table + BinaryPrimitives.ReadUInt16LittleEndian(
            bytes.AsSpan(table - Number(table) + 4 + 2 * n));
        int wallet = Follow(Field(Follow(12), 4));
        int vector = Follow(Field(wallet, 0));
        int row = Enumerable.Range(0, Number(vector)).Select(i => Follow(vector + 4 + i * 4))
            .Single(entry => Number(Field(entry, 0)) == 1);
        return Field(row, 1);
    }

    private static void CheckEdit(byte[] source, byte[] modified, int slot, long target)
    {
        byte[] expected = Unpack(source);
        BinaryPrimitives.WriteInt64LittleEndian(expected.AsSpan(CoinField(expected)), target);
        Check(expected.AsSpan().SequenceEqual(Unpack(modified)), $"第 {slot} 槽有非預期變動");
        Check(new SaveFile(modified, slot).Coins == target, $"第 {slot} 槽未讀回目標金額");
    }

    private static void CheckFormat(string root)
    {
        int oldCount = 0;
        for (int slot = 0; slot < 8; slot++)
        {
            var snapshot = SlotSnapshot.Open(root, slot);
            var save = new SaveFile(snapshot.Data, slot);
            var index = SlotIndex.Read(snapshot.History, save);
            Check(index.Automatic == (slot < 2) && index.Saved.Length > 0, $"第 {slot} 槽索引異常");
            string name = Path.Combine(root, "PlayerData", slot.ToString(CultureInfo.InvariantCulture));
            foreach (string path in new[] { name, name + ".old" })
            {
                if (!File.Exists(path)) continue;
                if (path != name) oldCount++;
                byte[] bytes = File.ReadAllBytes(path);
                var file = new SaveFile(bytes, slot);
                Check(bytes.AsSpan().SequenceEqual(file.WithCoins(file.Coins)), "無變更時改寫了壓縮資料");
                long target = file.Coins == 1 ? 2 : file.Coins - 1;
                CheckEdit(bytes, file.WithCoins(target), slot, target);
            }
        }
        Check(oldCount == 7, "隔離樣本應含 7 份舊檔");
        Console.WriteLine("通過 8 個存檔索引、15 份主檔與舊檔的原樣往返及單欄差異核對。");

        var sample = SlotSnapshot.Open(root, 2);
        byte[] data = sample.Data;
        var current = new SaveFile(data, 2);
        foreach (long target in new[] { 1L, SaveFile.Maximum })
            CheckEdit(data, current.WithCoins(target), 2, target);
        foreach (long target in new[] { -1L, 0L, SaveFile.Maximum + 1, long.MaxValue })
            Reject<InvalidDataException>(() => current.WithCoins(target), "超出輸入範圍");
        Reject<InvalidDataException>(() => new SaveFile(data, 3), "槽號錯置");
        Reject<InvalidDataException>(() => new SaveFile(data[..^1], 2), "壓縮檔截斷");
        Reject<InvalidDataException>(() => new SaveFile(data.Append((byte)1).ToArray(), 2), "未知尾碼");
        Reject<InvalidDataException>(() => Packed.Inflate(data, 1024), "解壓上限");
        Reject<InvalidDataException>(() => SlotIndex.Read(null, current), "遺失索引");
        Reject<InvalidDataException>(() => SlotIndex.Read(Packed.Deflate(new byte[4]), current), "索引長度錯誤");

        byte[] raw = Unpack(data);
        int offset = CoinField(raw);
        raw[offset + 8] ^= 1;
        Reject<InvalidDataException>(() => current.Verify(Packed.Deflate(raw), current.Coins), "累計收入遭到改動");
        raw[offset + 8] ^= 1;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(offset - 4), 2);
        Reject<InvalidDataException>(() => new SaveFile(Packed.Deflate(raw), 2), "貨幣 ID 重複");
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(offset - 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(12), int.MaxValue);
        Reject<InvalidDataException>(() => new SaveFile(Packed.Deflate(raw), 2), "主表越界");
        Console.WriteLine("通過金額上下限、錯槽、檔案損壞、索引異常、重複貨幣及累計收入保護。");
    }

    private static void Interrupt(string phase, Action operation)
    {
        bool reached = false;
        SlotSnapshot.TestHook = step =>
        {
            if (step != phase) return;
            reached = true;
            throw new IOException("模擬中斷");
        };
        try { Reject<IOException>(operation, "未回報中斷"); }
        finally { SlotSnapshot.TestHook = null; }
        Check(reached, "未執行到預定中斷點 " + phase);
    }

    private static void CheckStorage(string root, string work)
    {
        const int slot = 2;
        string main = Path.Combine(root, "PlayerData", "2");
        string backups = Path.Combine(work, "Backups");
        var initial = SlotSnapshot.Open(root, slot);
        var control = SlotSnapshot.Open(root, 3);
        var file = new SaveFile(initial.Data, slot);
        long target = file.Coins == SaveFile.Maximum ? file.Coins - 1 : file.Coins + 1;
        byte[] edited = file.WithCoins(target);
        void New(byte[] bytes) => file.Verify(bytes, target);
        void Old(byte[] bytes) => file.Verify(bytes, file.Coins);
        SlotSnapshot Apply() => initial.Commit(edited, backups, New);
        void Unchanged() => Check(SlotSnapshot.Open(root, slot).Fingerprint == initial.Fingerprint, "來源槽有變動");

        DateTime before = File.GetLastWriteTimeUtc(main);
        initial.Commit(file.WithCoins(file.Coins), backups, Old);
        Check(!Directory.Exists(backups) && File.GetLastWriteTimeUtc(main) == before, "相同金額產生備份或重寫檔案");
        string obstacle = Path.Combine(work, "不可建立子目錄");
        File.WriteAllText(obstacle, "測試備份路徑被檔案占用");
        Reject<IOException>(() => initial.Commit(edited, obstacle, New), "備份失敗仍寫回");
        Unchanged();
        Interrupt("BeforeBackup", () => Apply());
        Unchanged();
        foreach (string path in new[] { main, main + ".old", Path.Combine(root, "PlayerDataHistory", "0"), Path.Combine(root, "PlayerDataHistory", "0.old") })
        {
            byte[] saved = File.ReadAllBytes(path);
            DateTime time = File.GetLastWriteTimeUtc(path);
            byte[] external = (byte[])saved.Clone();
            external[^1] ^= 1;
            File.WriteAllBytes(path, external);
            File.SetLastWriteTimeUtc(path, time);
            Reject<IOException>(() => Apply(), "相同大小及時間戳的外部修改");
            Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(external), "蓋掉外部版本");
            File.WriteAllBytes(path, saved);
            File.SetLastWriteTimeUtc(path, time);
            Unchanged();
        }
        Check(!Directory.Exists(backups), "偵測到衝突後仍建立備份");
        Console.WriteLine("通過無變更跳過寫入、備份失敗、主檔與配套檔單一位元衝突。");

        // 在備份驗證後、實際替換前破壞備份，確認提交仍會中止。
        SlotSnapshot.TestHook = phase =>
        {
            if (phase != "BeforeReplace") return;
            string folder = Directory.GetDirectories(backups).Single();
            File.WriteAllBytes(Path.Combine(folder, "PlayerData", "2.old"), new byte[] { 1 });
        };
        try { Reject<InvalidDataException>(() => Apply(), "備份中途損毀"); }
        finally { SlotSnapshot.TestHook = null; }
        Unchanged();
        Interrupt("BeforeReplace", () => Apply());
        Unchanged();
        Check(!Directory.EnumerateFiles(Path.Combine(root, "PlayerData"), "*.tmp").Any(), "殘留未完成的暫存檔");
        string[] prior = Directory.GetDirectories(backups);
        Interrupt("AfterReplace", () => Apply());
        string backup = Directory.GetDirectories(backups).Except(prior).Single();
        Check(SlotSnapshot.ReadBackup(backup).Fingerprint == initial.Fingerprint, "備份不完整");
        CheckEdit(initial.Data, File.ReadAllBytes(main), slot, target);
        var retry = Apply();
        Check(Directory.GetDirectories(backups).Length == prior.Length + 1, "重試重複備份");
        Check(retry.Data.AsSpan().SequenceEqual(edited), "重試後狀態不明");
        Reject<IOException>(() => control.Restore(backup, backups, Old), "跨槽還原");
        var restored = retry.Restore(backup, backups, Old);
        Unchanged();
        Check(restored.Data.AsSpan().SequenceEqual(initial.Data), "還原後原壓縮檔不同");
        Check(SlotSnapshot.Open(root, slot).Restore(backup, backups, Old).BackupPath == null, "重啟後重複還原");
        Check(SlotSnapshot.Open(root, 3).Fingerprint == control.Fingerprint, "對照槽被修改");
        Console.WriteLine("通過替換前後中斷、冪等重試、跨槽攔截、逐位元組還原與對照槽核對。");

        string export = Path.Combine(work, "副本", "GameData");
        Reject<IOException>(() => initial.Export(Path.Combine(root, "副本"), edited, New), "副本與來源重疊");
        var copy = initial.Export(export, edited, New);
        string manifest = copy.BackupPath ?? throw new InvalidOperationException("副本缺少備份");
        CheckEdit(initial.Data, SlotSnapshot.Open(export, slot).Data, slot, target);
        Reject<IOException>(() => initial.Restore(manifest, backups, Old), "還原至錯誤路徑");
        copy.Restore(manifest, backups, Old);
        Check(SlotSnapshot.Open(export, slot).Fingerprint == initial.Fingerprint, "副本還原結果不同");
        string oldPath = Path.Combine(manifest, "PlayerData", "2.old");
        File.WriteAllBytes(oldPath, new byte[] { 1 });
        Reject<InvalidDataException>(() => SlotSnapshot.ReadBackup(manifest), "損壞的舊檔備份");
        Unchanged();
        Console.WriteLine("通過獨立副本匯出、限制還原路徑、完整復原與備份損壞攔截。");
    }

    internal static void Run(string originalGameData, string workRoot)
    {
        Check(!Directory.EnumerateFileSystemEntries(workRoot).Any(), "測試工作目錄須為空白");
        string root = Path.Combine(workRoot, "GameData");
        foreach (string folder in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string destination = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            foreach (string source in Directory.EnumerateFiles(Path.Combine(originalGameData, folder)))
            {
                string name = Path.GetFileName(source);
                if (!int.TryParse(Path.GetFileNameWithoutExtension(name), NumberStyles.None,
                    CultureInfo.InvariantCulture, out _)) continue;
                if (Path.GetExtension(name) is not ("" or ".old")) continue;
                File.WriteAllBytes(Path.Combine(destination, name), File.ReadAllBytes(source));
            }
        }
        CheckFormat(root);
        RoleChecks.Run(root, workRoot);
        LiveInventoryChecks.Run();
        CheckStorage(root, workRoot);
        StorageSafetyChecks.Run(root, workRoot);
    }
}
