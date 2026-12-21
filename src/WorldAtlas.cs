using System;
using System.Collections.Generic;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal enum AtlasKind { Item, Map, Treasure, Wreck, Discovery, Clue }
internal sealed record TreasureSource(string Kind,int Id,string Title,string Rule,string Detail,int TreasureId=0);
internal readonly record struct AtlasKey(AtlasKind Kind, int Id)
{
    internal string Label => Kind switch
    {
        Item=>"物品",Map=>"藏寶圖",Treasure=>"寶物",Wreck=>"沉船",Discovery=>"發現物",_=>"線索"
    };
    public override string ToString() => $"{Label} #{Id}";
}

internal sealed record AtlasEntry(AtlasKey Key, string Name, string NameKey, string Category,
    int ItemId=0, int ClueId=0, AtlasKey? Target=null, string Detail="",int ReverseMap=0)
{
    internal int Id => Key.Id;
    internal int? Only { get; init; }
    internal string IconKey { get; init; }="";
    internal bool MatchesMap(int map,AtlasKey? target)=>Key.Kind==Clue &&
        (ReverseMap==0 || ReverseMap==map) && (Target==null || Target==target);
    internal string Title => $"{(Name.Length==0 ? Category+"（缺名）" : Name)}　#{Id}";
}

// 只在同版文字目錄初始化時使用，不在索引中持有原始資料或讀取委派。
internal sealed record AtlasTables(Func<int,IEnumerable<int>> Rows, Func<int,int,int> Number,
    Func<int,int,string> Text, Func<int,int,int[]> Values, Func<int,int,string[]> Strings,
    IReadOnlyDictionary<string,string> Names,Func<int,int,byte> Flag,Func<int,int,long>? Long=null)
{
    internal string Caption(int row,int field) => Names.GetValueOrDefault(Text(row,field),"");
}

internal sealed record AtlasSource(string Method,string Reference,string Requirement="",
    int? Amount=null,int Port=0,int Role=0,AtlasKey? Owner=null,int? ViaClue=null,int BookId=0,string EventConditions="",string OptionCondition="")
{
    internal bool Candidate => Method is "寶物關聯" or "酒館線索" or "藏寶圖" or "來源待查" or "主角信物" or "關聯物品途徑";
}

internal sealed partial class WorldAtlas
{
    internal Dictionary<AtlasKey,AtlasPoint> Points { get; } = new();
    internal List<TreasureSource> TreasureSources { get; }=new();
    internal Dictionary<AtlasKey,List<AtlasSource>> Sources { get; } = new();
    internal Dictionary<AtlasKey,List<AtlasKey>> Related { get; } = new();
    internal Dictionary<AtlasKey,AtlasEntry> Entries { get; } = new();
    internal List<string> Issues { get; } = new();
    internal bool Loaded { get; private set; }
    internal string Evidence(AtlasKey key) => !Sources.TryGetValue(key,out var routes) ? "未接來源" :
        routes.Any(s=>!s.Candidate && s.ViaClue==null) ? "直接設定" : "僅有線索";

    internal void Load(AtlasTables t)
    {
        try { Build(t); Loaded=true; }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException
            or System.IO.InvalidDataException)
        {
            Entries.Clear(); Sources.Clear(); Related.Clear(); Points.Clear(); PositionNotes.Clear();
            TreasureSources.Clear();
            Issues.Clear();
            Loaded=false;
            Issues.Add("大地圖資料拒讀，保留原文字目錄。"+(ex is System.IO.InvalidDataException?ex.Message:ex.GetType().Name));
        }
    }

    private void Build(AtlasTables t)
    {
        var n=t.Number;
        void Add(AtlasEntry entry)
        {
            if (!Entries.TryAdd(entry.Key,entry))
                throw new System.IO.InvalidDataException($"{entry.Key} 重複或定義衝突");
        }
        AtlasEntry? Lookup(AtlasKey owner,AtlasKey key)
        {
            if (Entries.TryGetValue(key,out var e)) return e;
            if (key.Id!=0) Issues.Add($"{owner} 找不到{key}");
            return null;
        }
        var types=t.Rows(2832708).ToDictionary(r=>n(r,0),r=>t.Caption(r,2));
        foreach (int r in t.Rows(2420316))
        {
            var detail=string.Join("\n",new[]{t.Caption(r,2),t.Caption(r,3)}.Where(s=>s is not ("" or "0")).Distinct());
            Add(new(new(Item,n(r,0)),t.Caption(r,1),t.Text(r,1),types.GetValueOrDefault(n(r,5),"物品類別待查"),Detail:detail)
                {Only=t.Flag(r,10),IconKey=t.Text(r,4)});
        }
        foreach (int r in t.Rows(158012))
        {
            AtlasKind? kind=n(r,4) switch { 1=>Discovery,3=>Wreck,4=>Treasure,_=>null };
            Add(new(new(Clue,n(r,0)),t.Caption(r,1),t.Text(r,1),kind is { } type ? new AtlasKey(type,0).Label+"線索" : "線索",
                Target:kind is { } k && n(r,9)>0 ? new(k,n(r,9)) : null,Detail:t.Caption(r,2),ReverseMap:n(r,10)));
        }
        foreach (int r in t.Rows(252452))
            Add(new(new(Discovery,n(r,0)),t.Caption(r,1),t.Text(r,1),"發現物",Detail:t.Caption(r,21).Trim('*',' ','\n','\r')));
        foreach (int r in t.Rows(38033624))
        {
            var key=new AtlasKey(Treasure,n(r,0));
            var item=Lookup(key,new(Item,n(r,1)));
            Add(new(key,item?.Name??"",item?.NameKey??"","寶物",n(r,1),Detail:item?.Detail??""){Only=item?.Only});
        }
        foreach (int r in t.Rows(38151124))
            Add(new(new(Wreck,n(r,0)),"","","沉船"));

        // TreasureMap 的圖、目標、線索各有主鍵。無對應物品的圖也要保留。
        foreach (int r in t.Rows(38050980))
        {
            var key=new AtlasKey(Map,n(r,0));
            AtlasKind? kind=n(r,1) switch { 1=>Discovery,2=>Wreck,3=>Treasure,_=>null };
            AtlasKey? targetKey=kind is { } k ? new(k,n(r,2)) : null;
            var target=targetKey is { } raw ? Lookup(key,raw) : null;
            if (kind==null || n(r,2)==0) Issues.Add($"{key} 未知目標類型 {n(r,1)}／#{n(r,2)}");
            var item=Lookup(key,new(Item,key.Id));
            var clue=Lookup(key,new(Clue,n(r,3)));
            if (clue!=null && clue.ReverseMap!=0 && clue.ReverseMap!=key.Id)
                Issues.Add($"{key} 引用{clue.Key}，反向指向藏寶圖 #{clue.ReverseMap}");
            else if (clue?.Target is { } linked && linked!=target?.Key)
                Issues.Add($"{key} 引用{clue.Key}，線索指向{linked}，目標不符");
            else if (target is {Name:""} && clue is {Name.Length:>0})
                Entries[target.Key]=target with {Name=clue.Name,NameKey=clue.NameKey};
            var title=item??(clue?.MatchesMap(key.Id,targetKey)==true?clue:null);
            Add(new(key,title?.Name??"",title?.NameKey??"","藏寶圖",item?.Id??0,n(r,3),targetKey));
        }
        LoadSources(t);
        LoadSeaTreasures(t);
        LoadPoints(t);
    }
}
