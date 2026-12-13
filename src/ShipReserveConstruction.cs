using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record ShipProduction(int PortId, int Line, int ShipId, int Day, int Duration,
    float Speed, int ForSale, int? Order)
{
    // 遊戲逐日累加單精度值。直接乘天數在第七天起可能出現不同位元。
    internal float Progress(int day)
    {
        if (day<0 || day>=Duration) throw new InvalidDataException($"進度請選擇 0 至 {Duration-1} 日，完工由遊戲處理。");
        float value = 0;
        for (int i=0;i<day;++i) value += Speed;
        return value;
    }
}

internal sealed partial class SaveFile
{
    private sealed record ProductionRow(ShipProduction Value, int Field, int Table, int Progress);

    private ProductionRow[] ProductionRows()
    {
        int tail = Pointer(Table(Pointer(12),54)[1]);
        var result = new List<ProductionRow>();
        foreach (var place in PortRows())
        {
            var port = Table(place.Row,18);
            if (port[5]==0) continue;
            int id = place.Port.Id, build = Pointer(port[5]), end = Pointer(port[4]);
            var fields = Table(build,15);
            Require(WorldPorts.Locations.TryGetValue(id,out var location) && location.Kind==1 &&
                location.Facilities.Contains(6) && build>=place.Row+Size(place.Row) && build<=end-Size(build) &&
                end<place.End && Scalar(build,fields[0])==id && fields[0]==build+4 &&
                fields[7]==build+(fields[2]==0 ? 8 : 12) && fields[12]==build+Size(build)-12,
                $"港口 #{id} 的造船廠資料尚未核對。");
            var yard = Table(end,3);
            Require(Scalar(end,yard[0])==id,"船廠與存船港口不符。");
            int? order = OptionalInt(build,fields,2);
            int vector = Pointer(fields[7]), sales = Pointer(fields[12]);
            var entries = TableVector(fields[7],2).ToArray();
            Require(entries.Length==2 && sales>=build+Size(build) && sales<vector && vector<=end-36,
                "自然造船線與待售船清單不符。");
            var offers = TableVector(fields[12],128).ToArray();
            foreach (int offer in offers)
            {
                var data = Table(offer,2);
                Require(offer<=vector-Size(offer) && Scalar(offer,data[0])>0 && Pointer(data[1])<vector,
                    "待售船清單與自然造船線重疊。");
            }
            for (int i=0;i<entries.Length;i++)
            {
                int t=entries[i], pointer=vector+4+i*4;
                var line=Table(t,2,3);
                bool hasProgress=line.Length==3;
                Require(Size(t)==(hasProgress ? 16 : 12) && line[0]==t+4 && line[1]==t+8 &&
                    (!hasProgress || line[2]==t+12),"自然造船線欄位未核對。");
                int shipId=Scalar(t,line[0]);
                int speedBits=Scalar(t,line[1]);
                float speed=BitConverter.Int32BitsToSingle(speedBits);
                int duration=speed switch { 0.1f=>10, 0.05f=>20, 1f/30f=>30, 0.02f=>50, _=>0 };
                Require(duration>0 && FleetCatalog.Types.TryGetValue(shipId,out var type) && type.Dlc==0,
                    "自然造船的船型或速度未核對。");
                if (t>tail)
                {
                    // 原本零進度省略欄位。補建時保留所屬向量位置與原列位置，拒絕跨港、跨線引用。
                    int marker = Vtable(t)-8, originalLine=end-12;
                    var source = Table(originalLine,2);
                    Require(hasProgress && marker>=tail && Int(marker)==pointer && Int(marker+4)==originalLine &&
                        Size(originalLine)==12 && source[0]==originalLine+4 && source[1]==originalLine+8 &&
                        Scalar(originalLine,source[0])==shipId && Scalar(originalLine,source[1])==speedBits,
                        "補建的進度與原造船線不符。");
                    end=originalLine;
                }
                else
                {
                    Require(t+Size(t)==end,"自然造船線所屬港口或位置不符。");
                    end=t;
                }
                float progress=BitConverter.Int32BitsToSingle(OptionalInt(t,line,2) ?? 0);
                float expected=0;
                int day=0;
                while (day<duration && expected!=progress) { expected+=speed; day++; }
                Require(day<duration,"自然造船進度與逐日累計值不符。");
                result.Add(new(new(id,i+1,shipId,day,duration,speed,offers.Length,order),pointer,t,hasProgress ? line[2] : 0));
            }
            Require(end==vector+12,"造船線與向量的邊界不符。");
        }
        return result.ToArray();
    }

    internal ShipProduction[] ReadShipProduction() => ProductionRows().Select(r=>r.Value).ToArray();

    private byte[] BuildShipProduction(ShipProduction before, int day)
    {
        var row=ProductionRows().SingleOrDefault(r=>r.Value==before)
            ?? throw new InvalidDataException("港口、造船線或進度已變動。");
        Require(before.Order is null or -1 or 0,"此港有未核對的造船訂單，暫停調整。");
        float progress=before.Progress(day);
        if (day==before.Day) return raw;
        if (row.Progress!=0)
        {
            var copy=(byte[])raw.Clone();
            BinaryPrimitives.WriteSingleLittleEndian(copy.AsSpan(row.Progress,4),progress);
            return copy;
        }
        using var writer=new InventoryWriter(raw);
        writer.Write(row.Field);
        writer.Write(row.Table);
        int table=writer.BeginTable(16,4,8,12);
        writer.Point(row.Field,table);
        writer.Write(before.ShipId);
        writer.Write(before.Speed);
        writer.Write(progress);
        return writer.Finish();
    }

    internal byte[] WithShipProduction(ShipProduction before, int day)
    {
        byte[] data=BuildShipProduction(before,day);
        if (ReferenceEquals(data,raw)) return original;
        byte[] candidate=Packed.Deflate(data);
        VerifyShipProduction(candidate,before,day);
        return candidate;
    }

    internal void VerifyShipProduction(byte[] candidate, ShipProduction before, int day)
    {
        var read=new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildShipProduction(before,day)) &&
            read.ReadShipProduction().SequenceEqual(ReadShipProduction().Select(l=>l==before ? l with { Day=day } : l)),
            "造船進度、旁線、待售船、訂單或其他資料與預覽不符。");
    }
}
