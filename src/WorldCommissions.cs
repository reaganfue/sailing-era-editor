using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal sealed record StoryCondition(string Key,int[] Types,long[] Param,long[] Amount,long[] Param2,int? Result);
internal sealed record Commissions(Dictionary<int,StoryTask> Tasks,Dictionary<int,StoryGoal> Goals,
    Dictionary<string,StoryCondition> Conditions);

internal sealed partial class SaveFile
{
    // FBPlayerTask 欄 3–5。只讀本槽，不把動態資料加入同版索引。
    internal Commissions ReadCommissions(WorldStories settings)
    {
        var f=Table(Pointer(Table(Pointer(12),54)[11]),8,9);
        var result=new Commissions(new(),new(),new(StringComparer.Ordinal));
        int budget=raw.Length;
        IEnumerable<int> Rows(int index)=>f[index]==0?[]:TableVector(f[index],4096);
        int[] Offsets(int field,int width)
        {
            if (field==0) return [];
            int start=Pointer(field),length=Int(start);
            Require(length is >=0 and <=4096 && length<=budget/width,"委託向量長度異常。");
            budget-=length*width;
            At(start+4,length*width);
            return Enumerable.Range(0,length).Select(i=>start+4+i*width).ToArray();
        }
        int[] Values(int field)=>Offsets(field,4).Select(Int).ToArray();
        long[] Parameters(int field)=>Offsets(field,8).Select(Long).ToArray();
        string Key(int field)
        {
            if (field==0) return "";
            int p=Pointer(field),length=Int(p);
            Require(length is >=0 and <=512 && length<=budget && At(p+4,length+1)[length]==0,"委託文字鍵異常。");
            budget-=length;
            return Encoding.UTF8.GetString(At(p+4,length));
        }
        string[] Keys(int field)=>Offsets(field,4).Select(Key).ToArray();
        string Name(int field)=>settings.Names.GetValueOrDefault(Key(field),"");
        foreach (int row in Rows(3))
        {
            var t=Table(row,14);
            int id=Scalar(row,t[0]),type=OptionalInt(row,t,4)??0;
            Require(id>0 && result.Tasks.TryAdd(id,new(id,Name(t[2]),Name(t[1]),Name(t[3]),
                type,settings.Types.GetValueOrDefault(type,""),Values(t[5]).Where(i=>i!=0).ToArray(),
                Values(t[6]).Where(i=>i!=0).ToArray(),OptionalInt(row,t,7),Keys(t[8]),Keys(t[9]),
                Values(t[10]),Values(t[11]),0,null,true,OptionalInt(row,t,12)??0,OptionalInt(row,t,13)??0)),
                "動態委託編號無效或重複。");
        }
        foreach (int row in Rows(4))
        {
            var t=Table(row,9);
            int id=Scalar(row,t[0]);
            Require(id>0 && result.Goals.TryAdd(id,new(id,Name(t[1]),Name(t[2]),OptionalInt(row,t,3)??0,
                Keys(t[4]),Values(t[5]),OptionalInt(row,t,6)??0,[],0,[],OptionalInt(row,t,7)??0,
                OptionalInt(row,t,8)??0)),"動態目標編號無效或重複。");
        }
        foreach (int row in Rows(5))
        {
            var t=Table(row,6,7);
            string key=Key(t[0]);
            Require(key.Length>0 && result.Conditions.TryAdd(key,new(key,Values(t[2]),Parameters(t[3]),
                Parameters(t[4]),Parameters(t[5]),OptionalInt(row,t,6))),"動態條件鍵無效或重複。");
        }
        return result;
    }
}

internal sealed partial class WorldCatalog
{
    internal Commissions? Local { get; private set; }
    private void ReadCommissions(SaveFile file,WorldStories stories)
    {
        try { Local=file.ReadCommissions(stories); }
        catch (InvalidDataException ex) { Issues.Add(new("動態委託 · 根欄 11",0,ex.Message)); }
        Scanned["動態委託"]=Local?.Tasks.Count;
        Scanned["動態目標"]=Local?.Goals.Count;
        Scanned["動態條件"]=Local?.Conditions.Count;
    }

    internal StoryTask? ResolveTask(int id)
    {
        if (Local==null) return null;
        var fixedTask=DiscoveryCatalog.Current.Stories.Tasks.GetValueOrDefault(id);
        var local=Local.Tasks.GetValueOrDefault(id);
        return fixedTask!=null && local!=null?null:local??fixedTask;
    }
}
