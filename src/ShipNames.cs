using System;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // 本機原生樣本最長 21 個 UTF-8 位元組。僅約束新輸入，保留原有長名。
    internal const int ShipNameByteLimit=21;

    // 船名之前是艙室，之後是屬性。即使已另存長名，所有船艙和詞條仍以原欄位為界。
    private (string Name,int Boundary) ReadShipName(int field,long guid,int owner,int model)
    {
        int address=Pointer(field),boundary=address;
        bool moved=address>=owner;
        if (moved)
        {
            Require(address>=ExplorationTail(Table(Pointer(12),54))+16 &&
                Int(address-16)==field && Long(address-8)==guid,"船名與所選船隻的識別碼或位置不符。");
            boundary=Int(address-12);
            Require(boundary>=field+4 && boundary%4==0 && boundary<owner,"原船名區段未核對。");
        }
        int initial=Int(boundary);
        Require(initial>=0 && initial<owner-boundary-4 && raw[boundary+4+initial]==0,"船名越界或缺少結尾。");
        int length=Int(address);
        Require(length>=0 && length<raw.Length-address-4 && raw[address+4+length]==0 && (!moved || length>0),
            "船名字串長度或結尾未核對。");
        // 部分船型的完整名稱超過手動輸入限制。只接受與本船型完全相符的長名。
        if (moved && length>ShipNameByteLimit)
            Require(FleetCatalog.Types.TryGetValue(model,out var type) &&
                At(address+4,length).SequenceEqual(Encoding.UTF8.GetBytes(type.Name)),"船名超過限制且與船型不符。");
        string label=Encoding.UTF8.GetString(At(address+4,length));
        Require(!label.Contains('\uFFFD') && !label.Any(char.IsControl),"船名含無效文字。");
        return (label,boundary);
    }

    private (int Field,int Boundary,string Label,ShipType Type) ShipNameTarget(long guid)
    {
        var active=FleetRows(out _).SingleOrDefault(r=>r.Ship.Guid==guid);
        var stored=ReserveRows().SingleOrDefault(r=>r.Ship.Guid==guid);
        if (active!=null && stored!=null) throw new InvalidDataException("現役與寄放船識別碼重複。");
        if (active!=null) return (active.NameField,active.NameBoundary,active.Ship.Name,active.Ship.Type);
        if (stored!=null) return (stored.NameField,stored.NameBoundary,stored.Ship.Name,FleetCatalog.Types[stored.Ship.ShipId]);
        throw new InvalidDataException("找不到指定船隻，請重新選船。");
    }

    private static void CheckManualName(ShipType type,string original,string name)
    {
        Require(!type.HasFixedName,$"{type.Category}使用固定船名，無法手動改名。");
        if (name!=original) ValidateNameText(name,"船名",ShipNameByteLimit);
    }

    internal void ValidateShipName(long guid,string name)
    {
        var target=ShipNameTarget(guid);
        CheckManualName(target.Type,target.Label,name);
    }

    private static byte[] AppendShipName(byte[] source,int field,int boundary,long guid,string name)
    {
        var bytes=Encoding.UTF8.GetBytes(name);
        using var writer=new InventoryWriter(source);
        writer.Write(field);
        writer.Write(boundary);
        writer.Write(guid);
        writer.Point(field,writer.Position);
        writer.Write(bytes.Length);
        writer.Write(bytes);
        writer.Write((byte)0);
        return writer.Finish();
    }

    private byte[] BuildShipName(long guid,string name,bool sync)
    {
        var target=ShipNameTarget(guid);
        if (sync) Require(target.Type.HasFixedName && target.Type.Name==name,"只能同步本船型的固定名稱。");
        else CheckManualName(target.Type,target.Label,name);
        return name==target.Label ? raw : AppendShipName(raw,target.Field,target.Boundary,guid,name);
    }

    internal byte[] WithShipName(long guid,string name)=>SetShipName(guid,name,false);
    internal byte[] WithShipModelName(long guid)=>SetShipName(guid,ShipNameTarget(guid).Type.Name,true);

    private byte[] SetShipName(long guid,string name,bool sync)
    {
        var data=BuildShipName(guid,name,sync);
        if (ReferenceEquals(data,raw)) return original;
        var candidate=Packed.Deflate(data);
        CheckShipName(candidate,guid,name,sync);
        return candidate;
    }

    internal void VerifyShipName(byte[] bytes,long guid,string name)=>CheckShipName(bytes,guid,name,false);
    internal void VerifyShipModelName(byte[] bytes,long guid)=>CheckShipName(bytes,guid,ShipNameTarget(guid).Type.Name,true);

    private void CheckShipName(byte[] bytes,long guid,string name,bool sync)
    {
        var after=new SaveFile(bytes,Slot);
        Require(after.raw.AsSpan().SequenceEqual(BuildShipName(guid,name,sync)) &&
            after.ReadFleet().Select(s=>(s.Guid,s.Name)).SequenceEqual(ReadFleet().Select(s=>(s.Guid,s.Guid==guid ? name : s.Name))) &&
            after.ReadShipReserves().SequenceEqual(ReadShipReserves().Select(s=>s.Guid==guid ? s with { Name=name } : s)),
            "船名、船序、寄放船或其他資料與預覽不符。");
    }
}
