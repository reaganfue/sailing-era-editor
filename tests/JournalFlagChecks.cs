using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class JournalFlagChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("圖鑑提示驗收失敗，"+reason);
    }

    private static void Reject(Action action,string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截圖鑑提示異常，"+reason);
    }

    // 直接按 FBKnowledge 與各子表的欄序核對，保留未開放的「有線索、未登錄」項目作反例。
    private sealed class Layout(byte[] data)
    {
        internal int Number(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        internal int Follow(int p)=>p+Number(p);
        internal int Field(int row,int index)
        {
            int v=row-Number(row);
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(v))<=4+2*index) return 0;
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(v+4+2*index));
            return offset==0 ? 0 : row+offset;
        }
        internal int Vector(int column)=>Follow(Field(Follow(Field(Follow(12),40)),column));
        internal Dictionary<(string Category,int Id),int> Positions()
        {
            var result=new Dictionary<(string,int),int>();
            foreach (var (column,kind,index) in new[]{(0,"港口",3),(2,"書籍",1),(3,"貨品",4),(4,"同行人物",2),
                (5,"船型",1),(6,"發現物",3),(7,"航路圖",1)})
            {
                int list=Vector(column);
                for (int j=0;j<Number(list);j++)
                {
                    int row=Follow(list+4+4*j);
                    int flag=Field(row,index);
                    if (flag!=0 && data[flag]==1) result.Add((kind,Number(Field(row,0))),flag);
                }
            }
            return result;
        }
    }

    internal static void Run(string source)
    {
        if (Game.Build()!=Game.Supported)
        {
            Console.WriteLine("未執行圖鑑提示驗收，無法核對本機遊戲版本。");
            return;
        }
        byte[] Load(string name)=>File.ReadAllBytes(Path.Combine(source,"PlayerData",name));
        static byte[] Raw(byte[] bytes)=>Packed.Inflate(bytes,32<<20);
        static void Put(byte[] bytes,int p,int value)=>BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(p),value);
        var totals=new Dictionary<string,int>();
        for (int j=0;j<15;j++)
        {
            string name=j/2+(j%2==1 ? ".old" : "");
            var bytes=Load(name);
            var before=new SaveFile(bytes,j/2);
            var flags=before.ReadJournalFlags();
            var expected=Raw(bytes);
            var positions=new Layout(expected).Positions();
            var journal=before.ReadDiscoveryJournal();
            var logged=journal.Where(e=>e.Category=="發現物").Select(e=>e.Id).ToHashSet();
            foreach (var flag in flags)
            {
                Check(positions.Remove((flag.Category,flag.Id),out int field) && !string.IsNullOrWhiteSpace(flag.Name),
                    "不存在、重複或原提示未啟用");
                expected[field]=0;
                totals[flag.Category]=totals.GetValueOrDefault(flag.Category)+1;
            }
            Check(positions.Keys.All(k=>k.Category=="發現物" && !logged.Contains(k.Id)),
                "遺漏可選的圖鑑項目");
            if (flags.Length==0)
            {
                Check(name is "5" or "6","不應出現空白清單");
                continue;
            }
            var changed=before.WithJournalFlags(flags);
            var after=new SaveFile(changed,j/2);
            Check(expected.AsSpan().SequenceEqual(Raw(changed)) && after.ReadJournalFlags().Length==0,
                "更動了已選 IsNew 以外的資料，或有提示未清除");
            Check(journal.SequenceEqual(after.ReadDiscoveryJournal()) &&
                before.ReadBookEntries().SequenceEqual(after.ReadBookEntries()),"任務、線索、登錄、閱讀或獎勵改動");
            var oldRoutes=before.ReadSeaRoutes();
            var newRoutes=after.ReadSeaRoutes();
            Check(oldRoutes.Active.SequenceEqual(newRoutes.Active) && oldRoutes.Owned.SequenceEqual(newRoutes.Owned) &&
                oldRoutes.New.SequenceEqual(newRoutes.New) && before.ReadExploration().Ports.Select(p=>p with { IsNew=false })
                    .SequenceEqual(after.ReadExploration().Ports),"地圖探索、停靠或航線提示與圖鑑混用");
        }
        Check(totals.Count==7 && totals["書籍"]==121 && totals["發現物"]==56 && totals["港口"]==238 &&
            totals["航路圖"]==732 && totals["同行人物"]==33 && totals["船型"]==33 && totals["貨品"]==354,
            "15 檔七類新提示與已取得條件");

        var sample=Load("5.old");
        var fifth=new SaveFile(sample,5);
        var native=new SaveFile(Load("5"),5);
        var data=Raw(sample);
        var layout=new Layout(data);
        var hints=layout.Positions();
        var available=fifth.ReadJournalFlags();
        Check(hints.Count==232 && available.Length==214 && native.ReadJournalFlags().Length==0 &&
            new Layout(Raw(Load("5"))).Positions().Count==0 &&
            fifth.ReadDiscoveryJournal().SequenceEqual(native.ReadDiscoveryJournal()) &&
            fifth.ReadBookEntries().Select(b=>(b.Id,b.State)).SequenceEqual(native.ReadBookEntries().Select(b=>(b.Id,b.State))),
            "第 5 槽原生主舊檔的圖鑑新提示差異");
        Check(hints.ContainsKey(("發現物",64097)) && available.All(f=>f.Id!=64097) &&
            available.Any(f=>f.Category=="發現物" && f.Id==64023) && available.Any(f=>f.Category=="書籍" && f.Id==70059),
            "飛魚群只有線索應保留，曾侯乙編鐘及已讀書可選");
        var ship=available.Single(f=>f is { Category:"船型",Id:210 });
        var port=available.Single(f=>f is { Category:"港口",Id:210 });
        var single=fifth.WithJournalFlags([ship]);
        var next=new SaveFile(single,5);
        Check(next.ReadJournalFlags().SequenceEqual(available.Where(f=>f!=ship)) &&
            next.ReadJournalFlags().Contains(port),"同編號的港口提示應保留");
        var rest=next.WithJournalFlags(next.ReadJournalFlags());
        Check(rest.AsSpan().SequenceEqual(fifth.WithJournalFlags(available)),"連續操作與一次清除應相同");
        Reject(()=>fifth.WithJournalFlags([]),"空選取");
        Reject(()=>fifth.WithJournalFlags([ship,ship]),"重複選取");
        Reject(()=>fifth.WithJournalFlags([ship,port with { Name="錯誤目標" }]),"名稱已變動");
        Reject(()=>fifth.WithJournalFlags([new("發現物",64097,"飛魚群")]),"只有線索的發現物");
        Reject(()=>next.WithJournalFlags([ship]),"已清除的項目");
        Reject(()=>fifth.VerifyJournalFlags(single,[port]),"誤寫其他分類");
        Reject(()=>fifth.VerifyJournalFlags(rest,[ship]),"額外清除其他提示");
        foreach (var first in available.GroupBy(f=>f.Category).Select(g=>g.First()))
        {
            var broken=(byte[])data.Clone();
            broken[hints[(first.Category,first.Id)]]=2;
            Reject(()=>new SaveFile(Packed.Deflate(broken),5).ReadJournalFlags(),first.Category+"提示旗標無效");
        }
        var altered=(byte[])data.Clone();
        altered[hints[("發現物",64023)]-1]=0;
        Reject(()=>new SaveFile(Packed.Deflate(altered),5).WithJournalFlags([ship]),"圖鑑解鎖與登錄不一致");
        altered=(byte[])data.Clone();
        int vector=layout.Vector(5);
        Put(altered,vector+4,layout.Follow(vector+8)-(vector+4));
        Reject(()=>new SaveFile(Packed.Deflate(altered),5).WithJournalFlags([ship]),"同表兩筆指向同一列");
        altered=(byte[])data.Clone();
        Put(altered,vector+4,hints[("書籍",70059)]-7-(vector+4));
        Reject(()=>new SaveFile(Packed.Deflate(altered),5).ReadJournalFlags(),"船型指向書籍表");
        var cargo=available.First(f=>f.Category=="貨品");
        var member=available.First(f=>f.Category=="同行人物");
        altered=(byte[])data.Clone();
        altered[hints[(cargo.Category,cargo.Id)]-1]=0;
        Put(altered,hints[(member.Category,member.Id)]+1,9998);
        Put(altered,hints[(ship.Category,ship.Id)]+1,9999);
        var unsupported=new SaveFile(Packed.Deflate(altered),5);
        Check(unsupported.ReadJournalFlags().SequenceEqual(available.Except([cargo,member,ship])),
            "未解鎖貨品、未核對人物與船型應略過，保留其他分類");
        Reject(()=>unsupported.WithJournalFlags([cargo,port]),"混入未解鎖貨品");
        Console.WriteLine("通過 15 檔 1,567 筆圖鑑新提示、七類逐位元組對照、未登錄保護及異常拒絕。");
    }
}
