using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record RegionalNotoriety(int Area, int Value)
{
    // 本機 Area 表的名稱鍵，不套用同編號的 SeaArea 或港口分區。
    private static readonly string[] Names = ["","歐洲西部","歐洲東部","歐洲北部","極北地區","非洲西部",
        "印度洋","歐亞大陸北部","東亞","東南亞","大洋洲","歐亞大陸極東","加勒比","南美洲",
        "北美西部","阿拉斯加","北美東部","太平洋"];
    internal string Label => $"{Names[Area]}  #{Area}";
    public override string ToString() => $"{Label}　·　警戒值 {Game.Number(Value)}";
}

internal sealed partial class SaveFile
{
    // FBWorldAreaNotoriety 的兩張向量共用順序。縮短後保留零填充，以免位移影響其他根表區段。
    private RegionalNotoriety[] RegionalRecords(out int ids, out int values)
    {
        int[] root = Table(Pointer(12),54);
        int parent = Pointer(root[49]), end = Pointer(root[48]);
        var fields = Table(parent,2);
        ids = Pointer(fields[0],end);
        values = Pointer(fields[1],ids);
        int count = Int(ids), span = ids-values;
        Require(Size(parent) == 12 && fields[0] == parent+4 && fields[1] == parent+8 &&
            values == parent+12 && span == end-ids && span is >= 4 and <= 72 &&
            count is >= 0 and <= 17 && count == Int(values) && 4+4*count <= span,
            "地區與警戒值清單長度或位置不符。");
        var areas = new HashSet<int>();
        foreach (int row in TableVector(Table(Pointer(root[20]),2,4)[1],17))
        {
            int area = Scalar(row,Table(row,2)[0]);
            Require(area is >= 1 and <= 17 && areas.Add(area),"地區編號無效或重複。");
        }
        Require(areas.Count == 17,"地區資料不完整。");
        var records = new RegionalNotoriety[count];
        for (int j=0; j<span/4-1; j++)
        {
            int id = Int(ids+4+j*4), value = Int(values+4+j*4);
            if (j >= count) Require(id == 0 && value == 0,"警戒清單含未核對的尾端資料。");
            else
            {
                Require(areas.Remove(id) && value > 0, "地區惡名含重複、未知地區或非正值。");
                records[j] = new(id,value);
            }
        }
        return records;
    }

    internal RegionalNotoriety[] ReadNotoriety() => RegionalRecords(out _,out _);

    private byte[] BuildNotorietyReset(RegionalNotoriety target)
    {
        var records = RegionalRecords(out int ids,out int values);
        int index = Array.IndexOf(records,target);
        Require(index >= 0, "該地區沒有相符的警戒紀錄，請重新核對。");
        var copy = (byte[])raw.Clone();
        int remaining = records.Length-1;
        foreach (int vector in new[] { ids,values })
        {
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(vector),remaining);
            int first = vector+4+index*4;
            At(first+4,(remaining-index)*4).CopyTo(copy.AsSpan(first));
            copy.AsSpan(vector+4+remaining*4,4).Clear();
        }
        return copy;
    }

    internal byte[] WithNotorietyReset(RegionalNotoriety target)
    {
        var candidate = Packed.Deflate(BuildNotorietyReset(target));
        VerifyNotorietyReset(candidate,target);
        return candidate;
    }

    internal void VerifyNotorietyReset(byte[] candidate, RegionalNotoriety target)
    {
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildNotorietyReset(target)) &&
            read.ReadNotoriety().SequenceEqual(ReadNotoriety().Where(v => v != target)),
            "地區警戒或其他存檔資料與預覽不符。");
    }
}
