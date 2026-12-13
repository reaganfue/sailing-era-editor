using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SailingEra;

internal sealed partial class SlotSnapshot
{
    private sealed record CopyEntry(int Start, int End, bool Vacant, JsonElement Value);

    private Dictionary<int,CopyEntry> CopyEntries(out byte[] raw)
    {
        var data=new SaveFile(Data,Slot);
        SlotIndex.Read(History,data);
        raw=Packed.Inflate(History!,4<<20);
        var entries=new Dictionary<int,CopyEntry>();
        try
        {
            int size=BinaryPrimitives.ReadInt32LittleEndian(raw);
            var reader=new Utf8JsonReader(raw.AsSpan(4,size));
            if (!reader.Read() || reader.TokenType!=JsonTokenType.StartArray)
                throw new InvalidDataException("索引清單格式不符。");
            while (reader.Read() && reader.TokenType==JsonTokenType.StartObject)
            {
                int start=checked((int)reader.TokenStartIndex+4);
                using var doc=JsonDocument.ParseValue(ref reader);
                var value=doc.RootElement;
                var keys=value.EnumerateObject().Select(p=>p.Name).ToArray();
                int id=value.GetProperty("storageIndex").GetInt32();
                bool automatic=value.GetProperty("isAutoSave").GetBoolean();
                bool vacant=value.GetProperty("IsEmptyStorage").GetBoolean() && id>=2 && !automatic &&
                    value.GetProperty("selectedHeroId").GetInt32()==0 && value.GetProperty("mainHeroLevel").GetInt32()==0 &&
                    value.GetProperty("stayInPortId").GetInt32()==0 && value.GetProperty("stayAreaId").GetInt32()==0 &&
                    value.GetProperty("heros").GetArrayLength()==0 && value.GetProperty("endingHeros").GetArrayLength()==0;
                if (id is <0 or >9 || keys.Distinct().Count()!=keys.Length ||
                    !entries.TryAdd(id,new(start,checked((int)reader.BytesConsumed+4),vacant,value.Clone())))
                    throw new InvalidDataException("索引槽號或欄位重複，已停止複製。");
            }
            if (reader.TokenType!=JsonTokenType.EndArray || !entries.ContainsKey(Slot))
                throw new InvalidDataException("索引清單不完整。");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or JsonException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("無法確認索引中的手動空槽。",ex);
        }
        return entries;
    }

    // 保留來源及其餘物件的原始位元組。第二段共用資料只隨第一段長度平移。
    private SlotSnapshot CopyCandidate(int destination)
    {
        var entries=CopyEntries(out var raw);
        if (destination==Slot || !entries.TryGetValue(destination,out var target) || !target.Vacant)
            throw new InvalidDataException("僅可選擇索引明列空白的手動槽位。");
        using var output=new MemoryStream();
        using (var writer=new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            foreach (var property in entries[Slot].Value.EnumerateObject())
            {
                if (property.NameEquals("storageIndex")) writer.WriteNumber("storageIndex",destination);
                else if (property.NameEquals("isAutoSave")) writer.WriteBoolean("isAutoSave",false);
                else property.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        var payload=output.ToArray();
        int delta=payload.Length-(target.End-target.Start);
        var index=new byte[raw.Length+delta];
        raw.AsSpan(0,target.Start).CopyTo(index);
        payload.CopyTo(index,target.Start);
        raw.AsSpan(target.End).CopyTo(index.AsSpan(target.Start+payload.Length));
        BinaryPrimitives.WriteInt32LittleEndian(index,BinaryPrimitives.ReadInt32LittleEndian(raw)+delta);
        var history=Packed.Deflate(index);
        byte[] unpacked=Packed.Inflate(Data,32<<20);
        BinaryPrimitives.WriteInt32LittleEndian(unpacked,destination);
        var copy=Packed.Deflate(unpacked);
        var created=new SaveFile(copy,destination);
        if (SlotIndex.Read(history,created).Automatic ||
            !Packed.Inflate(copy,32<<20).AsSpan().SequenceEqual(unpacked))
            throw new InvalidDataException("新槽的主檔或手動索引未通過核對。");
        SlotIndex.Read(history,new SaveFile(Data,Slot));
        return new(GameDataPath,destination,[copy,null,history,files[3]]);
    }
}
