using System;
using System.Buffers.Binary;
using System.Collections.Generic;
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

    internal static void Events(string root)
    {
        var s=new Sample(root,0);
        int row=s.Row(s.Table(23),1,52007),id=s.Field(row,0);
        int vector=s.Child(s.Follow(s.Child(row,1)+4),0);
        Check(s.Read(vector)==3,"第 0 槽事件樣本不符");
        Dictionary<int,WorldEvent> Scan()=>s.FileCopy().ReadWorldEvents();
        var events=Scan();
        Check(events.Count==212 && events[52007].Flags is [var group] &&
            group.SequenceEqual(s.Bytes.Skip(vector+4).Take(3)) &&
            events[52007].Definition!.Groups.Single()[1].Contains("5200601"),"V05 本槽原始組、標記與對話條件失配");
        Check(events[54011].UnlinkedFacility && events[54011].Definition!.Name.Contains("#5400901") &&
            !events[54011].Definition!.Name.Contains("#5401101") && events[1].Definition!.Name=="移除議會任務 #131",
            "同號未掛接設施混入一般事件或動作誤配");
        s.Bytes[vector+4]=1;
        Check(Scan()[52007].Flags[0][0]==1,"本槽標記被靜態資料覆蓋");
        s.Set(vector,2);
        events=Scan();
        Check(events[52007] is {Definition:null,Issue:not null} && events[54011].Issue==null,"錯長誤用原說明或影響鄰項");
        s.Set(vector,3);
        s.Set(id,int.MaxValue);
        Check(Scan()[int.MaxValue] is {Definition:null,Issue:not null},"忽略未收錄鍵");
        s.Set(id,1);
        Check(Scan()[1] is {Definition:null,Issue:not null},"重號仍套用說明");
        s.Set(id,52007);
        s.Bytes[vector+4]=2;
        try { Scan(); throw new InvalidOperationException("接受未知事件標記"); }
        catch (InvalidDataException ex) when (ex.Message.Contains("標記")) { }
        Console.WriteLine("R03.b 通過事件組序、標記、未掛接同號設施、錯長、缺鍵、重號與異常。");
    }
}
