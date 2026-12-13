using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record JournalFlag(string Category,int Id,string Name);

internal sealed partial class SaveFile
{
    private static readonly Lazy<Dictionary<int,string>> JournalCargoNames=new(()=>
    {
        using var stream=typeof(SaveFile).Assembly.GetManifestResourceStream("ItemCatalog.tsv")
            ?? throw new InvalidDataException("缺少貨品名稱資料表。");
        using var reader=new StreamReader(stream);
        var result=new Dictionary<int,string>();
        while (reader.ReadLine() is string line)
        {
            if (line.Split('\t') is ["貨物",var key,var name] && int.TryParse(key,out int id) &&
                CargoCatalog.Value.ContainsKey(id)) result.Add(id,name);
        }
        return result;
    });

    // 第 5 槽舊檔至主檔的 FBKnowledge.IsNew 旗標由 1 變 0。與線索已讀、發現物狀態、
    // 學院閱讀紀錄、航線新提示及共用索引的圖鑑分開。未登錄發現物即使有線索仍保留原提示。
    private (JournalFlag Flag,int Position)[] JournalFlagRows()
    {
        var root=Table(Pointer(12),54);
        var (book,limit)=KnowledgeFields(root);
        var result=new List<(JournalFlag,int)>();
        var ports=ReadExploration().Ports;
        foreach (var port in ports.Where(p=>p.IsNew && p.Visit==PortVisit.Stayed && WorldPorts.Kind(p.Id) is 1 or 2))
        {
            int row=Pointer(port.Reference);
            Require(row+Size(row)<=limit,"港口新提示不在原圖鑑中。");
            result.Add((new("港口",port.Id,WorldPorts.Name(port.Id)),Table(row,4)[3]));
        }
        var catalog=DiscoveryCatalog.Current;
        var titles=catalog.Books.ToDictionary(b=>b.Id,b=>b.Name);
        var read=titles.Count==0 ? new HashSet<int>() : ReadCollegeBooks(root,catalog.Books);
        var logged=JournalDiscoveries(root).Select(r=>r.Entry).ToDictionary(e=>e.Id);
        var team=ReadRoleLanguages().Where(r=>r.InTeam).Select(r=>r.RoleId).ToHashSet();
        var maps=ReadSeaRoutes().Owned.ToHashSet();
        var locations=ports.Select(p=>p.Id).ToHashSet();
        // 只走訪各自向量內的列。編年史、成就和領獎欄位不在此列。
        foreach (int column in new[]{2,3,4,5,6,7})
        {
            int end=Pointer(book[column-1]);
            int columns=column switch { 3=>5,4=>3,6=>4,_=>2 };
            var seen=new HashSet<int>();
            foreach (int row in TableVector(book[column],4096))
            {
                int count=(Short(Vtable(row))-4)/2;
                Require(count<=columns && count>=(column==6 ? 2 : columns-1),"圖鑑列的欄位數未核對。");
                var fields=Table(row,count);
                int size=Size(row), id=Scalar(row,fields[0]);
                Require(row+size<=end && id>0 && seen.Add(id),"圖鑑編號重複或列位置重疊。");
                bool hasFlag=count==columns;
                int position=hasFlag ? fields[^1] : 0;
                Require(!hasFlag || position==row+7 && raw[position]<=1,"圖鑑新提示位置或數值異常。");
                bool fresh=hasFlag && raw[position]==1;
                if (column is 2 or 5 or 7)
                {
                    Require(hasFlag ? fields[0]==row+8 && size==12 : fields[0]==row+4 && size==8,
                        "書籍、船型或航路圖的欄位排列不符。");
                    if (fresh && column==2 && read.Contains(id))
                        result.Add((new("書籍",id,titles[id]),position));
                    if (fresh && column==5 && FleetCatalog.Types.TryGetValue(id,out var ship))
                        result.Add((new("船型",id,ship.Name),position));
                    if (fresh && column==7 && maps.Contains(id) && ChartRoutes.All.SingleOrDefault(r=>r.Id==id) is { } map)
                        result.Add((new("航路圖",id,map.Name),position));
                }
                else if (column==4)
                {
                    Require(hasFlag ? fields[0]==row+8 && fields[1]==row+12 && size is 16 or 18 :
                        fields[0]==row+4 && fields[1]==row+8 && size==12,"人物圖鑑欄位排列不符。");
                    string name=RoleNames.Hero(id);
                    if (fresh && Scalar(row,fields[1])==1 && team.Contains(id) && name!=$"角色 #{id}")
                        result.Add((new("同行人物",id,name),position));
                }
                else
                {
                    bool cargo=column==3;
                    int listField=fields[cargo ? 2 : 1];
                    int added=cargo && fields[1]!=0 ? 4 : 0;
                    int expected=count==2 ? 12 : 16+added;
                    Require(size==expected && fields[0]==row+(count==2 ? 4 : 8) &&
                        (added==0 || fields[1]==row+12) && listField==row+size-4 &&
                        Pointer(listField)==row+size,"貨品或發現物圖鑑欄位排列不符。");
                    var links=ExplorationIds(listField);
                    Require(row+size+4+links.Length*4<=end,"圖鑑的港口或線索清單越界。");
                    int unlocked=fields.Length>columns-2 ? fields[columns-2] : 0;
                    Require(unlocked==0 || unlocked==row+(hasFlag ? 6 : 7) && raw[unlocked]<=1,
                        "圖鑑解鎖欄位與新提示重疊或未核對。");
                    bool obtained=unlocked!=0 && raw[unlocked]==1;
                    if (cargo)
                    {
                        if (fresh && obtained && links.All(locations.Contains) &&
                            JournalCargoNames.Value.TryGetValue(id,out var label))
                            result.Add((new("貨品",id,label),position));
                    }
                    else
                    {
                        Require(obtained==logged.ContainsKey(id),"發現物登錄與圖鑑解鎖不符。");
                        if (fresh && obtained && logged[id].State!="狀態未核對" && logged[id].Name!="發現物名稱未核對")
                            result.Add((new("發現物",id,logged[id].Name),position));
                    }
                }
                end=row;
            }
            if (column==6) Require(logged.Keys.All(seen.Contains),"登錄的發現物不存在於圖鑑中。");
        }
        return result.ToArray();
    }

    internal JournalFlag[] ReadJournalFlags()=>JournalFlagRows().Select(r=>r.Flag).ToArray();

    private byte[] BuildJournalFlags(JournalFlag[] selected,out JournalFlag[] remaining)
    {
        var rows=JournalFlagRows();
        var chosen=selected.ToHashSet();
        var targets=rows.Where(r=>chosen.Contains(r.Flag)).ToArray();
        Require(selected.Length>0 && chosen.Count==selected.Length && targets.Length==chosen.Count,
            "請選擇不重複、已取得且仍有新提示的圖鑑項目。");
        remaining=rows.Where(r=>!chosen.Contains(r.Flag)).Select(r=>r.Flag).ToArray();
        var copy=(byte[])raw.Clone();
        foreach (var target in targets) copy[target.Position]=0;
        return copy;
    }

    internal byte[] WithJournalFlags(JournalFlag[] selected)
    {
        var data=Packed.Deflate(BuildJournalFlags(selected,out _));
        VerifyJournalFlags(data,selected);
        return data;
    }

    internal void VerifyJournalFlags(byte[] candidate,JournalFlag[] selected)
    {
        var read=new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildJournalFlags(selected,out var expected)) &&
            read.ReadJournalFlags().SequenceEqual(expected),"圖鑑提示、取得紀錄或其他內容與預覽不符。");
    }
}
