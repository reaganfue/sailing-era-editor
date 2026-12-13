using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal sealed record ShipEntry(int Id, int Type, string Name, int? Level, string Effect)
{
    public override string ToString() => $"{Name}{(Level is int n ? $" {n} 級" : "")}　·　{Effect}　#{Id}";
}

internal sealed record ShipEntries(ShipEntry[] Current, ShipEntry[] Factory, bool Special, bool CatalogAvailable,
    string? RestoreLockReason, int? RestoredMinimum, FleetSpace RestoredSpace, string RestoreImpact)
{
    internal bool MatchesFactory => CatalogAvailable && Current.SequenceEqual(Factory);
    internal string Summary
    {
        get
        {
            string text=Current.Length==0 ? "存檔未記錄船隻詞條。" :
                string.Join("\n",Current.Select(e=>e.ToString()));
            if (!CatalogAvailable) return text+"\n無法核對本機詞條資料與船型設定。";
            if (!Special) return text+"\n此船型沒有固定詞條組合。";
            if (MatchesFactory) return text+"\n與船型固定詞條一致。";
            return text+"\n與船型固定詞條不同。\n船型設定\n"+
                string.Join("\n",Factory.Select(e=>e.ToString()));
        }
    }
}

// Build 12609440。Ship.specialBuff 與航行中單船的 ListShipEntry 分開顯示。
// 造船條件 ShipBuff.shipType、culture、technology 不能當成獨特船型的固定詞條清單。
internal sealed class ShipEntryCatalog
{
    internal static readonly Lazy<ShipEntryCatalog?> Local=new(Load);
    internal readonly Dictionary<int,ShipEntry> Definitions=new();
    internal readonly Dictionary<int,ShipEntry[]> Factory=new();

    private static ShipEntryCatalog? Load()
    {
        byte[] data;
        try { data=ShipImages.ReadTextAssets(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
        // ReadTextAssets 已核對 Build 與資源雜湊，繁中名稱及效果文字只在本機讀取。
        int Int(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p,4));
        int Short(int p)=>BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p,2));
        int Follow(int p)=>p+Int(p);
        int Field(int row,int i)
        {
            int offset=Short(row-Int(row)+4+i*2);
            return offset==0 ? 0 : row+offset;
        }
        int Vector(int row,int i)=>Follow(Field(row,i));
        string Text(int row,int i)
        {
            int p=Vector(row,i);
            return Encoding.UTF8.GetString(data,p+4,Int(p));
        }
        IEnumerable<int> Rows(int p)=>Enumerable.Range(1,Int(p)).Select(i=>Follow(p+4*i));
        var names=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (int row in Rows(Vector(Follow(27696832),0)))
        {
            string key=Text(row,0);
            if (key.StartsWith("ShipEntry_",StringComparison.Ordinal)) names[key]=Text(row,1);
        }
        var effects=Rows(1487204).Select(row=>Text(row,0)).ToHashSet(StringComparer.Ordinal);
        var catalog=new ShipEntryCatalog();
        foreach (var group in Rows(7076796).GroupBy(row=>Int(Field(row,11)))) // ShipBuff.type
        {
            // 同一類型的五筆名稱各自帶級數。其餘單一效果未分級。
            bool graded=group.Count()==5;
            foreach (int row in group)
            {
                int id=Int(Field(row,0));
                string effect=Text(row,4);
                // 精工裝飾由 revisedPrice 提供售價修正，沒有 GameEffect 鍵。
                if (effect=="0" ? group.Key!=7 || Field(row,12)==0 :
                    effect!=$"ShipEntry_Effect_{id}" || !effects.Contains(effect)) return null;
                if (!names.TryGetValue(Text(row,2),out string? name) ||
                    !names.TryGetValue(Text(row,3),out string? description) || name.Length==0 ||
                    graded && name[^1] is not (>= '1' and <= '5')) return null;
                catalog.Definitions.Add(id,new(id,group.Key,graded ? name[..^1] : name,
                    graded ? name[^1]-'0' : null,description));
            }
        }
        foreach (int row in Rows(6919096)) // Ship.special 與 Ship.specialBuff
        {
            int id=Int(Field(row,0)), flag=Field(row,44), list=Vector(row,45);
            var ids=Enumerable.Range(1,Int(list)).Select(i=>Int(list+4*i)).ToArray();
            if (flag==0)
            {
                if (ids is not [0]) return null;
                catalog.Factory.Add(id,[]);
            }
            else
            {
                if (data[flag]!=1 || ids.Length==0 || !ids.All(catalog.Definitions.ContainsKey)) return null;
                catalog.Factory.Add(id,ids.Select(i=>catalog.Definitions[i]).ToArray());
            }
        }
        return catalog;
    }
}

internal sealed partial class SaveFile
{
    private ShipRow EntryShip(long shipGuid) =>
        FleetRows(out _).SingleOrDefault(r=>r.Ship.Guid==shipGuid)
        ?? throw new InvalidDataException("此船不在主角艦隊。");

    internal ShipEntries ReadShipEntries(long shipGuid) => ReadShipEntries(EntryShip(shipGuid));

    private ShipEntries ReadShipEntries(ShipRow row)
    {
        // FleetRows 已核對詞條向量的實例邊界，包含補建船長後搬移到檔尾的向量。
        int table=row.TypeField-12;
        var fields=Table(table,23);
        int field=fields[22];
        int list=field==0 ? 0 : Pointer(field);
        var catalog=ShipEntryCatalog.Local.Value;
        var current=Enumerable.Range(1,list==0 ? 0 : Int(list)).Select(i=>Int(list+4*i))
            .Select(id=>catalog?.Definitions.GetValueOrDefault(id) ?? new ShipEntry(id,0,"未核對詞條",null,"效果未核對"))
            .ToArray();
        var ship=row.Ship;
        var factory=catalog?.Factory.GetValueOrDefault(ship.ShipId);
        int? minimum=null;
        var space=ship.Space;
        string? LockReason()
        {
            if (factory==null) return "無法核對本機船型與詞條設定。";
            if (factory.Length==0) return "此船型沒有固定詞條。";
            if (current.Length!=0) return "此船已有詞條，保留原有組合。";
            // 第 7 槽的五艘船均逐序對上 specialBuff。拒絕未見過的組合與需要其他連動的效果。
            bool known=(ship.ShipId,factory.Select(e=>e.Id).ToArray()) switch
            {
                (252,[5,29,24,48,49]) or (261,[20,15,4,45,40]) or (262,[20,15,9,45,50]) or
                (263,[20,15,29,46,41]) or (264,[20,15,42,46,36]) => true,
                _ => false
            };
            if (!known) return "缺少相同船型的原生詞條對照。";
            if (fields[7]==0 && (raw[table+6]!=0 || fields[5]!=table+20 || fields[6]!=table+32 ||
                !ship.SailingDays.HasValue || Size(table)>112 || ship.Cabins.Count(c=>c.Id==103)!=1 ||
                ship.Cabins.Single(c=>c.Id==103).HeroId!=0))
                return "此船的船長欄或船長室無法核對。";
            int tail=Pointer(Table(Pointer(12),54)[1]);
            // 原生空向量的下一欄即船裝數量。換型後原船裝雖停用，首筆仍須指向船名之前。
            bool ordinary=(fields[7]==0 || fields[7]==table+48) && list==table+Size(table) &&
                (Pointer(row.GearField)==list+4 || Pointer(row.GearField)>tail &&
                Int(list+4) is >=1 and <=64 && Int(list+8)>=4*Int(list+4) && Int(list+8)%4==0 &&
                Int(list+8)<=row.NameBoundary-list-20);
            bool promoted=fields[7]==table+Size(table)-4 && Vtable(table)>tail &&
                Int(Vtable(table)-4)==table && list==Vtable(table)+56 && Int(list-4)==field &&
                Int(list+4)==row.GearField && Int(list+8)==row.CabinField;
            if (field==0 || field+4!=fields[1] || !ordinary && !promoted)
                return "原船的空詞條位置尚未核對。";
            // 原生五型的耐久、側舷、帆力等仍存原廠基準，士氣與損傷現值依各船航次改變。
            if (ship.TypeLockReason is { } layoutIssue) return layoutIssue;
            if (ship.LegacyTypeLockReason!=null) return "補回固定詞條前，請先將船況與自訂數值還原至船型基準。";
            foreach (int id in new[] {15,18,25,46,50})
            {
                int value=id==18 ? 60 : 100;
                if (!ship.Stats.TryGetValue(id,out var stat) || stat.Base!=value || stat.Origin!=value)
                    return "此船的效果相關基準與原生船不同。";
            }
            if (ship.ShipId is 252 or 263)
            {
                // #29 操船輔助。只採同型原生船的 BaseData 和 OriginData，不外推取整規則。
                var prop=row.Properties[45];
                int t=Pointer(prop.PointerField);
                int required=ship.ShipId==252 ? 30 : 63;
                if (ship.Type.MinimumCrew!=(ship.ShipId==252 ? 35 : 75) || Size(t)!=16 || Short(Vtable(t))!=10 ||
                    prop.Fields[0]!=t+8 || prop.Fields[1]!=t+12 || ship.Crew<required)
                    return "此船最低水手欄位或實際人數與原生對照不符。";
                minimum=required;
            }
            if (ship.ShipId==252)
            {
                // #24 擴充船艙只增加 8 格效果，不得重複加進屬性 14 或 CargoBag 的基礎容量。
                // LockedCapacity 是補給實占，保留補給量、實占與分配比例。
                if (ship.Stats[14].Base!=10 || ReadVoyageResources().Space!=space ||
                    (long)space.Base+2L*space.Warehouses+space.EntryBonus+8>int.MaxValue ||
                    space.Goods<space.Used || space.Total-space.Goods<space.Reserved)
                    return "現有貨艙與補給占用未能核對。";
                var next=space with { EntryBonus=space.EntryBonus+8 };
                if (next.Goods<space.Goods || next.Goods>4096 || next.Total-next.Goods<space.Reserved)
                    return "增加詞條後的貨艙或補給艙超出可核對範圍。";
                space=next;
            }
            return null;
        }
        string? reason=LockReason();
        string impact=minimum==null ? "保留船型、船裝、艙室、派任、基礎值和目前耐久。" :
            $"最低水手（基準與原值）　{ship.Type.MinimumCrew} → {minimum} 人，現有 {ship.Crew} 人不變。"+
            "\n保留其他基礎值、目前耐久、船裝、艙室及派任。";
        if (space!=ship.Space)
            impact+=$"\n艦隊總載量　{ship.Space.Total} → {space.Total} 格（詞條另加 8 格）"+
                $"\n貨艙　{ship.Space.Goods} → {space.Goods} 格　·　補給艙　{ship.Space.Total-ship.Space.Goods} → {space.Total-space.Goods} 格"+
                $"\n保留分配比例、現有貨品 {space.Used} 件與補給占用 {space.Reserved} 格。";
        if (fields[7]==0) impact+="\n補建空白船長欄，保留日後換旗艦的空間。船長室仍然無人。";
        impact+="\n詞條效果與重算時機待遊戲內確認。";
        return new(current,factory?.ToArray() ?? [],factory is { Length:>0 },factory!=null,reason,
            minimum,space,reason==null ? impact : "");
    }

    private byte[] BuildFactoryEntries(long shipGuid)
    {
        var row=EntryShip(shipGuid);
        var entries=ReadShipEntries(row);
        if (entries.RestoreLockReason is string reason) throw new InvalidDataException(reason);
        int table=row.TypeField-12;
        var fields=Table(table,23);
        int field=fields[22];
        // 沿用換旗艦的詞條、船裝及艙室排列和來源標記。
        var source=raw;
        if (entries.RestoredMinimum is int minimum)
        {
            var prop=row.Properties[45];
            source=WriteShipStats([(prop,prop.Stat.WithBase(minimum))]);
        }
        using var writer=new InventoryWriter(source);
        // 省略船長時，將緊鄰表尾的原向量長度零登記為空船長，旗艦旗標仍為零。
        if (fields[7]==0) WriteCaptainLayout(writer,table,fields);
        writer.Write(field);
        writer.Point(field,writer.Position);
        writer.Write(entries.Factory.Length);
        foreach (var entry in entries.Factory) writer.Write(entry.Id);
        writer.Write(row.GearField);
        writer.Write(row.CabinField);
        void CopyRows(int pointer,int[] items)
        {
            int first=writer.Vector(pointer,items.Length);
            for (int i=0;i<items.Length;i++) writer.Point(first+4*i,writer.CopyItem(raw,items[i]));
        }
        CopyRows(row.GearField,row.GearRows);
        CopyRows(row.CabinField,row.Rooms);
        return writer.Finish();
    }

    internal byte[] WithFactoryEntries(long shipGuid)
    {
        var candidate=Packed.Deflate(BuildFactoryEntries(shipGuid));
        VerifyFactoryEntries(candidate,shipGuid);
        return candidate;
    }

    internal void VerifyFactoryEntries(byte[] candidate,long shipGuid)
    {
        var expected=BuildFactoryEntries(shipGuid);
        var read=new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected),"補回固定詞條以外的資料已變動。");
        var before=ReadFleet();
        var after=read.ReadFleet();
        var plan=ReadShipEntries(shipGuid);
        Require(before.Length==after.Length && read.ReadShipEntries(shipGuid).MatchesFactory,
            "船隻數或船型固定詞條回讀不符。");
        if (plan.RestoredSpace!=before[0].Space)
            Require(read.ReadVoyageResources()==(ReadVoyageResources() with { Space=plan.RestoredSpace }),
                "詞條載量、貨艙分配、補給或艦隊歷練回讀不符。");
        for (int i=0;i<before.Length;i++)
        {
            var a=before[i];
            var b=after[i];
            ShipStat Expected(ShipStat value) =>
                a.Guid==shipGuid && value.Id==45 && plan.RestoredMinimum is int minimum ? value.WithBase(minimum) : value;
            Require(a.Guid==b.Guid && a.ShipId==b.ShipId && a.Name==b.Name && a.Flagship==b.Flagship &&
                a.Captain==b.Captain && a.SailingDays==b.SailingDays && plan.RestoredSpace==b.Space &&
                a.Stats.Count==b.Stats.Count && a.Stats.All(p=>b.Stats.GetValueOrDefault(p.Key)==Expected(p.Value)) &&
                a.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId)).SequenceEqual(b.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId))) &&
                a.Gear.Select(g=>(g.Id,g.SlotIndex)).SequenceEqual(b.Gear.Select(g=>(g.Id,g.SlotIndex))),
                "補回詞條後船況、船裝、艙位或派任回讀不符。");
        }
    }
}
