using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SailingEra;

internal sealed partial class SlotSnapshot
{
    private const string IndexReceipt = "index.after";

    private SlotSnapshot Pair(byte[] data,byte[] history) =>
        new(GameDataPath,Slot,[(byte[])data.Clone(),files[1],(byte[])history.Clone(),files[3]]);

    // 僅換掉選中物件的指定數字。保留其他槽、時間、JSON 的空白、未知鍵及第二段共用資料。
    internal byte[] UpdatedIndex(byte[] data)
    {
        var before = new SaveFile(Data,Slot);
        var after = new SaveFile(data,Slot);
        SlotIndex.Read(History,before);
        if (before.Hero!=after.Hero || before.Port!=after.Port ||
            before.Level!=after.Level && (before.Level>99 || after.Level is <1 or >99) ||
            before.SeaArea!=after.SeaArea && (after.Port!=0 || after.SeaArea is <1 or >16))
            throw new InvalidDataException("主角、港口、海域或新等級與索引同步條件不符。");
        if (before.Level==after.Level && before.SeaArea==after.SeaArea) return History!;
        var raw = Packed.Inflate(History!,4 << 20);
        if (before.Level!=after.Level) raw=IndexNumber(raw,"mainHeroLevel",after.Level);
        if (before.SeaArea!=after.SeaArea) raw=IndexNumber(raw,"stayAreaId",after.SeaArea);
        byte[] result=Packed.Deflate(raw);
        SlotIndex.Read(result,after);
        return result;
    }

    private byte[] IndexNumber(byte[] raw,string name,int value)
    {
        int size = BinaryPrimitives.ReadInt32LittleEndian(raw);
        var reader = new Utf8JsonReader(raw.AsSpan(4,size));
        int start=-1, end=-1;
        if (!reader.Read() || reader.TokenType!=JsonTokenType.StartArray) throw new InvalidDataException("索引清單不符。");
        while (reader.Read() && reader.TokenType==JsonTokenType.StartObject)
        {
            int? id=null;
            int mark=-1, stop=-1;
            while (reader.Read() && reader.TokenType==JsonTokenType.PropertyName)
            {
                bool number=reader.ValueTextEquals("storageIndex"), selected=reader.ValueTextEquals(name);
                if (!reader.Read()) throw new InvalidDataException("索引不完整。");
                if (number)
                {
                    if (id!=null || reader.TokenType!=JsonTokenType.Number || !reader.TryGetInt32(out int key))
                        throw new InvalidDataException("索引槽號無效或重複。");
                    id=key;
                }
                if (selected)
                {
                    if (mark>=0 || reader.TokenType!=JsonTokenType.Number || !reader.TryGetInt32(out _))
                        throw new InvalidDataException($"索引欄位 {name} 無效或重複。");
                    mark=checked((int)reader.TokenStartIndex+4);
                    stop=checked((int)reader.BytesConsumed+4);
                }
                reader.Skip();
            }
            if (id==Slot) { start=mark; end=stop; }
        }
        if (start<4 || end<=start || reader.TokenType!=JsonTokenType.EndArray)
            throw new InvalidDataException($"找不到可同步的索引欄位 {name}。");
        var token=Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture));
        int delta=token.Length-(end-start);
        var updated=new byte[raw.Length+delta];
        raw.AsSpan(0,start).CopyTo(updated);
        token.CopyTo(updated,start);
        raw.AsSpan(end).CopyTo(updated.AsSpan(start+token.Length));
        BinaryPrimitives.WriteInt32LittleEndian(updated,size+delta);
        return updated;
    }

    private void VerifyIndex(byte[] data,byte[] history)
    {
        var expected=UpdatedIndex(data);
        SlotIndex.Read(history,new SaveFile(data,Slot));
        if (!Packed.Inflate(expected,4<<20).AsSpan().SequenceEqual(Packed.Inflate(history,4<<20)))
            throw new InvalidDataException("索引含預期同步項目之外的變更，已停止寫入。");
    }

    internal SlotSnapshot CommitIndexed(byte[] candidate,byte[] history,string backupRoot,Action<byte[]> validate)
    {
        var next=Pair(candidate,history);
        VerifyIndex(next.Data,next.History!);
        validate(next.Data);
        if (next.History.AsSpan().SequenceEqual(History)) return Commit(next.Data,backupRoot,validate);
        CheckWriteFolder(GameDataPath);
        string[] paths=[Path.Combine(GameDataPath,names[0]),Path.Combine(GameDataPath,names[2])];
        foreach (string path in paths)
        {
            RejectLink(Path.GetDirectoryName(path)!);
            RejectLink(path);
        }
        return Locked(current=>
        {
            if (current.Fingerprint==next.Fingerprint) return current;
            if (current.Fingerprint!=Fingerprint) throw new IOException(Conflict);
            current.VerifySingle(resolve:true);
            string backup=Backup(backupRoot,next);
            string receipt=Path.Combine(backup,IndexReceipt);
            WriteNew(receipt,next.History!);
            string suffix=$".{Guid.NewGuid():N}.tmp";
            string[] stage=[paths[0]+suffix,paths[1]+suffix];
            string[] previous=[stage[0]+".previous",stage[1]+".previous"];
            var partial=Candidate(GameDataPath,next.Data);
            bool mainReplaced=false, originalVerified=false, indexReplaced=false;
            try
            {
                WriteNew(stage[0],next.Data);
                WriteNew(stage[1],next.History!);
                TestHook?.Invoke("BeforeReplace");
                if (!File.ReadAllBytes(stage[0]).AsSpan().SequenceEqual(next.Data) ||
                    !File.ReadAllBytes(stage[1]).AsSpan().SequenceEqual(next.History) ||
                    !File.ReadAllBytes(receipt).AsSpan().SequenceEqual(next.History))
                    throw new IOException("暫存檔或索引備份核對失敗。");
                CheckReceipt(backup,next);
                Verify();
                CheckReplacement(paths[0],stage[0],previous[0]);
                File.Replace(stage[0],paths[0],previous[0]);
                mainReplaced=true;
                if (!File.ReadAllBytes(previous[0]).AsSpan().SequenceEqual(Data))
                    throw new IOException($"主檔於替換時改變，已保留在 {previous[0]}。");
                originalVerified=true;
                TestHook?.Invoke("BetweenReplacements");
                CheckReceipt(backup,next);
                if (!File.ReadAllBytes(receipt).AsSpan().SequenceEqual(next.History))
                    throw new IOException("同步索引備份已變動。");
                partial.Verify();
                if (!File.ReadAllBytes(stage[1]).AsSpan().SequenceEqual(next.History))
                    throw new IOException("暫存索引已改變。");
                CheckReplacement(paths[1],stage[1],previous[1]);
                File.Replace(stage[1],paths[1],previous[1]);
                indexReplaced=true;
                if (!File.ReadAllBytes(previous[1]).AsSpan().SequenceEqual(History))
                    throw new IOException($"索引於替換時改變，已保留在 {previous[1]}。");
                TestHook?.Invoke("AfterReplace");
                var result=next.Verify(validate);
                result.BackupPath=backup;
                if (File.Exists(previous[0]) && File.ReadAllBytes(previous[0]).AsSpan().SequenceEqual(Data))
                    File.Delete(previous[0]);
                if (File.Exists(previous[1]) && File.ReadAllBytes(previous[1]).AsSpan().SequenceEqual(History))
                    File.Delete(previous[1]);
                return result;
            }
            catch (Exception ex)
            {
                if (mainReplaced && originalVerified && !indexReplaced)
                {
                    try
                    {
                        if (File.ReadAllBytes(paths[0]).AsSpan().SequenceEqual(next.Data))
                        {
                            // 原主檔仍持有防寫控制代碼，Windows 無法把它直接當作替換來源。
                            // 僅用第一次替換時核對過的記憶體快照，磁碟上的暫存路徑可能已被換走。
                            string rollbackPath=paths[0]+$".{Guid.NewGuid():N}.restore";
                            string displaced=paths[0]+$".{Guid.NewGuid():N}.displaced";
                            var prior=Data;
                            WriteNew(rollbackPath,prior);
                            if (!File.ReadAllBytes(rollbackPath).AsSpan().SequenceEqual(prior))
                                throw new IOException("復原暫存檔無法核對。");
                            if (Path.Exists(displaced)) throw new IOException("復原暫存位置已占用。");
                            File.Replace(rollbackPath,paths[0],displaced);
                            if (!File.ReadAllBytes(displaced).AsSpan().SequenceEqual(next.Data))
                                throw new IOException($"復原時主檔已改變，保留在 {displaced}。");
                            File.Delete(displaced);
                            if (File.Exists(previous[0]) && File.ReadAllBytes(previous[0]).AsSpan().SequenceEqual(prior))
                                File.Delete(previous[0]);
                        }
                        Verify();
                    }
                    catch (Exception rollback)
                    {
                        throw new SlotWriteException(backup,$"同步中斷，請先核對主檔與索引。備份位於 {backup}。{rollback.Message}",ex);
                    }
                    throw new SlotWriteException(backup,$"同步中斷，已復原主檔。備份位於 {backup}。{ex.Message}",ex);
                }
                throw new SlotWriteException(backup,$"請重讀並核對主檔與索引。備份位於 {backup}。{ex.Message}",ex);
            }
            finally
            {
                if (!mainReplaced && File.Exists(stage[0]) && File.ReadAllBytes(stage[0]).AsSpan().SequenceEqual(next.Data))
                    File.Delete(stage[0]);
                if (!indexReplaced && File.Exists(stage[1]) && File.ReadAllBytes(stage[1]).AsSpan().SequenceEqual(next.History))
                    File.Delete(stage[1]);
            }
        },replaceIndex:true);
    }
}
