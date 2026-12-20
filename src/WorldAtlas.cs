using System;
using System.Collections.Generic;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal enum AtlasKind { 物品, 藏寶圖, 寶物, 沉船, 發現物, 線索 }
internal readonly record struct AtlasKey(AtlasKind Kind, int Id)
{
    public override string ToString() => $"{Kind} #{Id}";
}

internal sealed record AtlasEntry(AtlasKey Key, string Name, string NameKey, string Category,
    int ItemId=0, int ClueId=0, AtlasKey? Target=null, string Detail="")
{
    internal int Id => Key.Id;
    internal string Title => $"{(Name.Length==0 ? Category+"（缺名）" : Name)}　#{Id}";
}

// 只在同版文字目錄初始化時使用，不在索引中持有原始資料或讀取委派。
internal sealed record AtlasTables(Func<int,IEnumerable<int>> Rows, Func<int,int,int> Number,
    Func<int,int,string> Text, Func<int,int,int[]> Values, Func<int,int,string[]> Strings,
    IReadOnlyDictionary<string,string> Names,Func<int,int,byte> Flag)
{
    internal string Caption(int row,int field) => Names.GetValueOrDefault(Text(row,field),"");
}

internal sealed record AtlasSource(string Method,string Reference,string Requirement="",
    int? Amount=null,int Port=0,int Role=0,AtlasKey? Owner=null);

internal sealed partial class WorldAtlas
{
    internal Dictionary<AtlasKey,AtlasPoint> Points { get; } = new();
    internal Dictionary<AtlasKey,List<AtlasSource>> Sources { get; } = new();
    internal Dictionary<AtlasKey,List<AtlasKey>> Related { get; } = new();
    internal Dictionary<AtlasKey,AtlasEntry> Entries { get; } = new();
    internal List<string> Issues { get; } = new();

    internal void Load(AtlasTables t)
    {
        var n=t.Number;
        void Add(AtlasEntry entry)
        {
            if (!Entries.TryAdd(entry.Key,entry))
                Issues.Add($"{entry.Key} " + (Entries[entry.Key]==entry ? "重複" : "定義衝突"));
        }
        AtlasEntry? Lookup(AtlasKey owner,AtlasKey key)
        {
            if (Entries.TryGetValue(key,out var e)) return e;
            if (key.Id!=0) Issues.Add($"{owner} 找不到{key}");
            return null;
        }
        var types=t.Rows(2832708).ToDictionary(r=>n(r,0),r=>t.Caption(r,2));
        foreach (int r in t.Rows(2420316))
            Add(new(new(物品,n(r,0)),t.Caption(r,1),t.Text(r,1),types.GetValueOrDefault(n(r,5),"物品類別待查")));
        foreach (int r in t.Rows(158012))
        {
            AtlasKind? kind=n(r,4) switch { 1=>發現物,3=>沉船,4=>寶物,_=>null };
            Add(new(new(線索,n(r,0)),t.Caption(r,1),t.Text(r,1),kind+"線索",
                Target:kind is { } k && n(r,9)>0 ? new(k,n(r,9)) : null,Detail:t.Caption(r,2)));
        }
        foreach (int r in t.Rows(252452))
            Add(new(new(發現物,n(r,0)),t.Caption(r,1),t.Text(r,1),"發現物",Detail:t.Caption(r,21).Trim('*',' ','\n','\r')));
        foreach (int r in t.Rows(38033624))
        {
            var key=new AtlasKey(寶物,n(r,0));
            var item=Lookup(key,new(物品,n(r,1)));
            Add(new(key,item?.Name??"",item?.NameKey??"","寶物",n(r,1)));
        }
        foreach (int r in t.Rows(38151124))
            Add(new(new(沉船,n(r,0)),"","","沉船"));

        // TreasureMap 的圖、目標、線索各有主鍵。無對應物品的圖也要保留。
        foreach (int r in t.Rows(38050980))
        {
            var key=new AtlasKey(藏寶圖,n(r,0));
            AtlasKind? kind=n(r,1) switch { 1=>發現物,2=>沉船,3=>寶物,_=>null };
            var target=kind is { } k ? Lookup(key,new(k,n(r,2))) : null;
            var item=Lookup(key,new(物品,key.Id));
            var clue=Lookup(key,new(線索,n(r,3)));
            if (clue?.Target is { } linked && linked!=target?.Key)
                Issues.Add($"{key} 引用{clue.Key}，線索指向{linked}，目標不符");
            else if (target is {Name:""} && clue is {Name.Length:>0})
                Entries[target.Key]=target with {Name=clue.Name,NameKey=clue.NameKey};
            var title=item??clue;
            Add(new(key,title?.Name??"",title?.NameKey??"","藏寶圖",item?.Id??0,n(r,3),target?.Key));
        }
        LoadSources(t);
        LoadPoints(t);
    }
}
