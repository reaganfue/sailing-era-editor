using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal readonly record struct SeaFloatingProgress(
    bool ListedForGeneration,bool LoggedByLookout,bool ContentRecord,bool CollectionRecord)
{
    internal string Describe() => $"本槽生成名單 {(ListedForGeneration?"有紀錄":"未列入")}　·　"+
        $"瞭望名單 {(LoggedByLookout?"有紀錄":"未列入")}　·　內容鍵 {(ContentRecord?"有紀錄":"未列入")}　·　"+
        $"拾取名單 {(CollectionRecord?"有紀錄":"未列入")}\n本次拾取未核對";
}

internal sealed partial class SaveFile
{
    // Build 12609440，FBPlayerData.Floating。名單以補給來源 ID 記錄，未提供本輪唯一實例或建立日。
    internal IReadOnlyDictionary<int,SeaFloatingProgress> ReadSeaFloatingProgress()
    {
        var root=Table(Pointer(12),54);
        int end=Pointer(root[45]==0?root[43]:root[45]),start=Pointer(root[46],end);
        var used=new List<(int Start,int End)>();
        var vtables=new HashSet<int>();
        int remaining=end-start;
        void Mark(int at,int length)
        {
            Require(at>=start && length>0 && at<=end-length && length<=remaining,
                "漂浮補給區段超出範圍。");
            used.Add((at,at+length));
            remaining-=length;
        }
        int[] ReadTable(int row,int columns)
        {
            Require(row>=start && row<=end-4,"漂浮補給表超出範圍。");
            var fields=Table(row,columns);
            Mark(row,Size(row));
            int vt=Vtable(row),length=Short(vt);
            if (vt<end && vt+length>start && vtables.Add(vt)) Mark(vt,length);
            var present=fields.Where(field=>field!=0).ToArray();
            Require(present.Distinct().Count()==present.Length,"漂浮補給欄位重疊。");
            foreach (int field in present) Scalar(row,field);
            return fields;
        }
        (int At,int Count) Vector(int field)
        {
            if (field==0) return (0,0);
            int at=Pointer(field,end),count=Int(at);
            Require(at>=start+Size(start) && count>=0 && count<=(end-at-4)/4,
                "漂浮補給名單長度異常。");
            Mark(at,4+count*4);
            return (at+4,count);
        }
        HashSet<int> Ids(int field)
        {
            var (at,count)=Vector(field);
            var ids=new HashSet<int>();
            for(int i=0;i<count;i++)
            {
                int id=Int(at+i*4);
                Require(id>0 && ids.Add(id),"漂浮補給名單含無效或重複的編號。");
            }
            return ids;
        }

        var fields=ReadTable(start,5);
        var collected=Ids(fields[0]);
        var lookout=Ids(fields[1]);
        var contents=Ids(fields[2]);
        var (entries,count)=Vector(fields[3]);
        Require(count==contents.Count,"漂浮補給的內容鍵與內容表數量不符。");
        for (int i=0;i<count;i++)
        {
            int child=Pointer(entries+i*4,end);
            Require(child>=entries+count*4,"漂浮補給的內容表與名單重疊。");
            ReadTable(child,4);
        }
        var generated=Ids(fields[4]);
        int boundary=start;
        foreach (var interval in used.OrderBy(p=>p.Start))
        {
            Require(interval.Start>=boundary,"漂浮補給的資料區段重疊。");
            boundary=interval.End;
        }
        return generated.Union(lookout).Union(contents).Union(collected).ToDictionary(id=>id,
            id=>new SeaFloatingProgress(generated.Contains(id),lookout.Contains(id),contents.Contains(id),collected.Contains(id)));
    }
}
