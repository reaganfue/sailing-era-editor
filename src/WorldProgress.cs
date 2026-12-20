using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record AtlasStock(int Bag,int Cargo,bool Gained)
{
    public override string ToString() => $"背包 {Bag}　·　船艙 {Cargo}　·　{(Gained?"曾取得":"取得紀錄未列入")}";
}

internal sealed class AtlasProgress
{
    internal Dictionary<AtlasKey,string> States { get; }=new();
    internal Dictionary<AtlasKind,string> Errors { get; }=new();
    internal Dictionary<int,AtlasStock> Stock { get; }=new();

    internal string Describe(AtlasKey k) => Errors.TryGetValue(k.Kind,out string? reason) ? "拒讀　"+reason :
        States.GetValueOrDefault(k,k.Kind==AtlasKind.Item?"背包及船艙未列入，無取得紀錄":"本槽未列入此紀錄");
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
                foreach (var (id,value) in entries) result.States.Add(new(kind,id),value);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            { result.Errors[kind]=ex.Message; }
        }
        Scan(AtlasKind.Item,()=>
        {
            var bag=EquipmentInventory().Bag.GroupBy(e=>e.Id).ToDictionary(g=>g.Key,g=>g.Sum(e=>e.Count));
            var cargo=ReadCargoUnits().GroupBy(e=>e.Id).ToDictionary(g=>g.Key,g=>g.Count());
            var history=ReadGainedItems().ToHashSet();
            foreach (int id in history.Union(bag.Keys).Union(cargo.Keys))
                result.Stock[id]=new(bag.GetValueOrDefault(id),cargo.GetValueOrDefault(id),history.Contains(id));
            return result.Stock.ToDictionary(p=>p.Key,p=>p.Value.ToString());
        });
        Scan(AtlasKind.Map,()=>
        {
            var values=new Dictionary<int,string>();
            foreach (int row in TableVector(Table(Pointer(root[13]),2,3)[0],4096))
            {
                var fields=Table(row,3);
                int id=Scalar(row,fields[0]);
                Require(fields[1]!=0 && fields[2]!=0,"圖面標記欄位不全。");
                float x=BitConverter.Int32BitsToSingle(Int(fields[1])),y=BitConverter.Int32BitsToSingle(Int(fields[2]));
                Require(id>0 && float.IsFinite(x) && float.IsFinite(y) &&
                    values.TryAdd(id,FormattableString.Invariant($"圖面標記 X {x:R}、Y {y:R}")),"圖面標記值無效或重複。");
            }
            return values;
        });
        Scan(AtlasKind.Treasure,()=>ExpeditionRecords(Table(Pointer(root[31]),10),3,6,8,"已挖掘"));
        Scan(AtlasKind.Wreck,()=>ExpeditionRecords(Table(Pointer(root[33]),7),2,4,6,"已打撈"));
        Scan(AtlasKind.Discovery,()=>JournalDiscoveries(root).ToDictionary(e=>e.Entry.Id,e=>e.Entry.State));
        return result;
    }

    private Dictionary<int,string> ExpeditionRecords(int[] fields,int clues,int contents,int found,string action)
    {
        var keys=ExplorationIds(fields[clues]);
        int flags=Pointer(fields[clues+1]);
        Require(Int(flags)==keys.Length && flags+4+keys.Length<=Pointer(fields[clues]),"線索與旗標長度不符。");
        var marked=new Dictionary<int,byte>();
        for (int i=0;i<keys.Length;i++)
        {
            byte flag=raw[flags+4+i];
            Require(flag<=1,"未知線索旗標。");
            marked.Add(keys[i],flag);
        }
        var completed=fields[0]==0?new HashSet<int>():ExplorationIds(fields[0]).ToHashSet();
        var items=ExplorationIds(fields[contents]).ToHashSet();
        var known=ExplorationIds(fields[found]).ToHashSet();
        return keys.Union(completed).Union(items).Union(known).ToDictionary(id=>id,id=>string.Join("　·　",
            marked.TryGetValue(id,out var f)?$"有線索（旗標 {f}）":"線索未列入",
            known.Contains(id)?"有發現紀錄":"發現未列入",items.Contains(id)?"有物品資料":"物品資料未列入",
            completed.Contains(id)?action:"完成名單未列入"));
    }
}
