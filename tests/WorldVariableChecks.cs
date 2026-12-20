using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class WorldVariableChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("世界變數驗收失敗，"+reason);
    }

    // 直接按隔離樣本的原始表位置取對照，所有異常都在記憶體內建立。
    private sealed class Sample(string root,int slot)
    {
        internal readonly byte[] Bytes=Packed.Inflate(File.ReadAllBytes(Path.Combine(root,"PlayerData",slot.ToString())),32<<20);
        internal int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(p));
        internal void Set(int p,int value)=>BinaryPrimitives.WriteInt32LittleEndian(Bytes.AsSpan(p),value);
        internal int Follow(int p)=>p+Read(p);
        internal int Field(int row,int i)=>row+BinaryPrimitives.ReadUInt16LittleEndian(Bytes.AsSpan(row-Read(row)+4+2*i));
        internal int Child(int row,int i)=>Follow(Field(row,i));
        internal int Table(int i)=>Child(Follow(12),i);
        internal int Row(int parent,int col,int id)
        {
            int list=Child(parent,col);
            return Enumerable.Range(1,Read(list)).Select(i=>Follow(list+i*4)).Single(t=>Read(Field(t,0))==id);
        }
        internal SaveFile FileCopy()=>new(Packed.Deflate(Bytes),slot);
    }

    internal static void Journal(string root)
    {
        var s=new Sample(root,4);
        int tasks=s.Table(11),row=s.Row(tasks,2,45301),clue=s.Row(s.Table(8),0,10003);
        int group=s.Read(s.Field(row,1)),flag=s.Field(clue,2);
        Check(s.Read(s.Field(tasks,0))==45301 && s.Field(row,2)==row && s.Bytes[flag]==1,"第 4 槽樣本不符");
        var entries=s.FileCopy().ReadDiscoveryJournal();
        Check(entries.Single(e=>e.Id==45301).TaskData is {Tracking:45301, DaysLeft:null} task && task.Group==group &&
            entries.Single(e=>e.Id==998201).TaskData?.Tracking==45301,"V03 未保留追蹤、組序或期限缺欄");
        var other=new Sample(root,7);
        int clues=other.Child(other.Table(8),0);
        int omitted=Enumerable.Range(1,other.Read(clues)).Select(i=>other.Follow(clues+i*4))
            .Count(t=>BinaryPrimitives.ReadUInt16LittleEndian(other.Bytes.AsSpan(t-other.Read(t)))==6);
        Check(entries.Single(e=>e.Id==10003).ClueFlag==1 && omitted==59 &&
            other.FileCopy().ReadDiscoveryJournal().Count(e=>e.Category=="現有線索" && e.ClueFlag==null)==omitted &&
            entries.Where(e=>e.Category=="完成線索").All(e=>e.ClueFlag==null),"V04 未分開未讀、缺欄與完成清單");
        s.Bytes[flag]=0;
        s.Set(s.Field(tasks,0),0);
        entries=s.FileCopy().ReadDiscoveryJournal();
        Check(entries.Single(e=>e.Id==10003).ClueFlag==0 && entries.Single(e=>e.Id==45301).TaskData?.Tracking==0,
            "明寫 0 被視為缺欄");
        s.Bytes[flag]=2;
        entries=s.FileCopy().ReadDiscoveryJournal();
        Check(entries.Any(e=>e.Category=="未核對" && e.Name=="線索") && entries.Any(e=>e.TaskData!=null),
            "無效線索污染其他類別");
        Console.WriteLine("R03.a 通過 V03、V04 原值、欄位省略、明零與局部拒讀。");
    }
}
