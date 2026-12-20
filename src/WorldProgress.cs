using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record AtlasStock(long? Bag,int? Cargo,bool Gained)
{
    public override string ToString() => $"{(Bag==null?"背包未核對":$"背包 {Bag}")}　·　{(Cargo==null?"船艙未核對":$"船艙 {Cargo}")}　·　{(Gained?"曾取得":"取得紀錄未列入")}";
}

internal sealed class AtlasProgress
{
    internal Dictionary<AtlasKey,string> States { get; }=new();
    internal Dictionary<AtlasKind,string> Errors { get; }=new();
    internal Dictionary<int,AtlasStock> Stock { get; }=new();
    internal Dictionary<int,string> UnmatchedMarks { get; }=new();
    internal string? CargoError { get; set; }
    internal string? BagError { get; set; }
    internal int Room { get; set; }

    internal string Describe(AtlasKey k) => Errors.TryGetValue(k.Kind,out string? reason) ? "拒讀　"+reason :
        States.GetValueOrDefault(k,k.Kind==AtlasKind.Item?new AtlasStock(BagError==null?0:null,CargoError==null?0:null,false).ToString():"本槽未列入此紀錄");
}

internal sealed partial class SaveFile
{
    internal AtlasProgress ReadAtlasProgress()
    {
        var result=new AtlasProgress();
        var root=Table(Pointer(12),54);
        void Scan(AtlasKind kind,Func<Dictionary<int,string>> read)
        {
            try
            {
                var entries=read();
                foreach (var (id,value) in entries)
                {
                    var key=new AtlasKey(kind,id);
                    if (kind==AtlasKind.Map)
                    {
                        var definitions=DiscoveryCatalog.Current.Atlas.Entries;
                        var clue=new AtlasKey(AtlasKind.Clue,id);
                        bool hasMap=definitions.TryGetValue(key,out var map);
                        bool hasClue=definitions.ContainsKey(clue);
                        if (!hasMap && hasClue) key=clue;
                        else if (!hasMap || (hasClue && map!.ClueId!=id))
                        {
                            result.UnmatchedMarks[id]=$"{value}，{(hasMap?"圖與線索同號":"定義未核對")}，未配對";
                            continue;
                        }
                    }
                    result.States.Add(key,value);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            { result.Errors[kind]=ex.Message; }
        }
        Scan(AtlasKind.Item,()=>
        {
            var bag=new Dictionary<int,InventoryAmount>();
            try
            {
                var totals=ReadBagTotals();
                result.Room=totals.Capacity-totals.Used;
                bag=totals.Items;
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            { result.BagError=ex.Message; }
            var cargo=new Dictionary<int,int>();
            try { cargo=ReadCargoUnits().GroupBy(e=>e.Id).ToDictionary(g=>g.Key,g=>g.Count()); }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            { result.CargoError=ex.Message; }
            var history=ReadGainedItems().ToHashSet();
            foreach (int id in history.Union(bag.Keys).Union(cargo.Keys))
                result.Stock[id]=new(result.BagError==null?bag.GetValueOrDefault(id)?.Count??0:null,
                    result.CargoError==null?cargo.GetValueOrDefault(id):null,history.Contains(id));
            return result.Stock.ToDictionary(p=>p.Key,p=>p.Value.ToString());
        });
        Scan(AtlasKind.Map,()=>
        {
            var values=new Dictionary<int,string>();
            int table=Pointer(root[13]),bound=Pointer(root[12]);
            int field=Table(table,2,3)[0],vector=Pointer(field,bound);
            Require(vector>=table+Size(table) && Int(vector)<=(bound-vector-4)/4,"圖面標記超出所屬區段。");
            foreach (int row in TableVector(field,4096))
            {
                var fields=Table(row,3);
                Require(row<=bound-Size(row),"圖面標記資料越界。");
                int id=Scalar(row,fields[0]);
                Require(fields[1]!=0 && fields[2]!=0,"圖面標記欄位不全。");
                float x=BitConverter.Int32BitsToSingle(Scalar(row,fields[1])),y=BitConverter.Int32BitsToSingle(Scalar(row,fields[2]));
                Require(id>0 && float.IsFinite(x) && float.IsFinite(y) &&
                    values.TryAdd(id,FormattableString.Invariant($"圖面標記 X {x:R}、Y {y:R}")),"圖面標記值無效或重複。");
            }
            return values;
        });
        Scan(AtlasKind.Treasure,()=>ExpeditionRecords(Pointer(root[31]),Pointer(root[30]),10,3,6,8,"已挖掘"));
        Scan(AtlasKind.Wreck,()=>ExpeditionRecords(Pointer(root[33]),Pointer(root[32]),7,2,4,6,"已打撈"));
        Scan(AtlasKind.Discovery,()=>JournalDiscoveries(root).ToDictionary(e=>e.Entry.Id,e=>e.Entry.State));
        return result;
    }

    private Dictionary<int,string> ExpeditionRecords(int table,int bound,int columns,int clues,int contents,int found,string action)
    {
        var fields=Table(table,columns);
        int[] Ids(int index)
        {
            int at=Pointer(fields[index],bound);
            Require(at>=table+Size(table) && Int(at)<=(bound-at-4)/4,"探索紀錄超出所屬區段。");
            return ExplorationIds(fields[index]);
        }
        var keys=Ids(clues);
        int flags=Pointer(fields[clues+1],bound);
        Require(flags>=table+Size(table) && Int(flags)==keys.Length && flags+4+keys.Length<=Pointer(fields[clues]),"線索與旗標長度不符。");
        var marked=new Dictionary<int,byte>();
        for (int i=0;i<keys.Length;i++)
        {
            byte flag=raw[flags+4+i];
            Require(flag<=1,"未知線索旗標。");
            marked.Add(keys[i],flag);
        }
        var completed=fields[0]==0?new HashSet<int>():Ids(0).ToHashSet();
        var items=Ids(contents).ToHashSet();
        var known=Ids(found).ToHashSet();
        return keys.Union(completed).Union(items).Union(known).ToDictionary(id=>id,id=>string.Join("　·　",
            marked.TryGetValue(id,out var f)?$"有線索（旗標 {f}）":"線索未列入",
            known.Contains(id)?"有發現紀錄":"發現未列入",items.Contains(id)?"有物品資料":"物品資料未列入",
            completed.Contains(id)?action:"完成名單未列入"));
    }
}
