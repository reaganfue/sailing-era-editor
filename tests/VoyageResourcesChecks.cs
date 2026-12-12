using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class VoyageResourcesChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException($"補給與歷練驗收失敗，{reason}");
    }

    private static void Reject(Action change, string reason)
    {
        try { change(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("未攔截" + reason);
    }

    private static byte[] Unpack(byte[] data) => Packed.Inflate(data, 32 * 1024 * 1024);

    // 從樣本獨立取得兩筆目前持有量、預留格及比例，用來逐位元組比對。
    private static (int Exp,int Supply,int Used,int Ratio) Locations(byte[] data)
    {
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Field(int p,int n) => p + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p - Int(p) + 4 + n * 2));
        int Follow(int field) => field + Int(field);
        int root = Follow(12);
        int list = Follow(Field(Follow(Field(root,4)),0));
        int Amount(int id) => Field(Enumerable.Range(0,Int(list)).Select(i => Follow(list + 4 + 4 * i))
            .Single(row => Int(Field(row,0)) == id),1);
        int team = Follow(Field(Follow(Field(Follow(Field(root,18)),0)),0));
        int cargo = Follow(Field(team,4));
        return (Amount(2),Amount(4),Field(cargo,1),Field(cargo,2));
    }

    internal static void Run(string root)
    {
        int count = 0, excess = 0;
        for (int slot = 0; slot < 8; slot++)
        {
            string path = Path.Combine(root,"PlayerData",slot.ToString());
            foreach (string sample in new[] { path, path + ".old" }.Where(File.Exists))
            {
                var bytes = File.ReadAllBytes(sample);
                var file = new SaveFile(bytes,slot);
                var v = file.ReadVoyageResources();
                Check(v.Experience == file.FleetExperience && v.Supply == file.Supplies &&
                    v.Space?.Reserved == (v.Supply + 199) / 200, "預留格或貨幣持有量");
                Check(file.WithVoyageResources(v.Experience,v.Supply,v.SupplySlots).AsSpan().SequenceEqual(bytes),
                    "無變更時修改壓縮資料");
                if (v.Supply > v.Capacity)
                {
                    var changed = file.WithVoyageResources(v.Experience + 1,v.Supply,v.SupplySlots);
                    byte[] expected = Unpack(bytes);
                    BinaryPrimitives.WriteInt64LittleEndian(expected.AsSpan(Locations(expected).Exp),v.Experience + 1);
                    Check(Unpack(changed).AsSpan().SequenceEqual(expected), "高於已知容量時應保留原補給與占用格");
                    excess++;
                }
                count++;
            }
        }
        Check(count == 15 && excess > 0, "缺少完整樣本或額外艙位樣本");
        byte[] original = File.ReadAllBytes(Path.Combine(root,"PlayerData","2"));
        var source = new SaveFile(original,2);
        var before = source.ReadVoyageResources();
        var old = before.Space!.Value;
        int slots = before.SupplySlots + 1;
        long supply = (slots - 1) * 200L + 1;
        long exp = before.Experience + 99;
        byte[] candidate = source.WithVoyageResources(exp,supply,slots);
        var read = new SaveFile(candidate,2);
        var next = read.ReadVoyageResources();
        Check(read.Supplies == supply && read.FleetExperience == exp && next.SupplySlots == slots &&
            next.Space?.Reserved == slots && next.Space?.Used == old.Used && next.Space?.Goods == old.Goods - 1,
            "補給占用進位、分配比例與現有貨品");
        var expectedBytes = Unpack(original);
        var fields = Locations(expectedBytes);
        BinaryPrimitives.WriteInt64LittleEndian(expectedBytes.AsSpan(fields.Exp),exp);
        BinaryPrimitives.WriteInt64LittleEndian(expectedBytes.AsSpan(fields.Supply),supply);
        BinaryPrimitives.WriteInt32LittleEndian(expectedBytes.AsSpan(fields.Used),slots);
        BinaryPrimitives.WriteSingleLittleEndian(expectedBytes.AsSpan(fields.Ratio),(old.Total-slots)/(float)old.Total);
        Check(Unpack(candidate).AsSpan().SequenceEqual(expectedBytes),"累計收入、貨品或其他資料變動");
        var exact = new SaveFile(read.WithVoyageResources(exp,200,slots),2).ReadVoyageResources();
        Check(exact.Space?.Reserved == 1, "整格上限占用");
        Check(before.Plan(exp,before.Capacity,before.SupplySlots).Supply == before.Capacity,"補給上限");
        Reject(() => source.WithVoyageResources(exp,before.Capacity+1,before.SupplySlots), "補給超量");
        Reject(() => source.WithVoyageResources(exp,1,old.Total-old.Used+1), "貨艙不足");
        Reject(() => source.WithVoyageResources(-1,1,1), "負歷練");
        Reject(() => source.WithVoyageResources(exp,0,0), "空補給艙");
        Reject(() => source.VerifyVoyageResources(read.WithCoins(read.Coins-1),exp,supply,slots),"額外改動金幣");
        var invalid = Unpack(original);
        BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(fields.Used),old.Reserved+1);
        var broken = new SaveFile(Packed.Deflate(invalid),2);
        Check(broken.ReadVoyageResources().SupplyIssue != null,"補給占用不一致未標示");
        Reject(() => broken.WithVoyageResources(exp,supply,slots),"補給占用不一致");
        Console.WriteLine($"通過 {count} 檔補給占用、艦隊歷練、上限及貨艙連動，保留 {excess} 筆超出常駐容量的補給。");
    }
}
