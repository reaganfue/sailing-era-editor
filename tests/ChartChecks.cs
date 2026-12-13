using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class ChartChecks
{
    private static void Check(bool test, string message)
    {
        if (!test) throw new InvalidOperationException("海圖測試失敗，"+message);
    }

    private static void Reject(Action run, string message)
    {
        try { run(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("應拒絕"+message);
    }

    internal static void Run(string dir)
    {
        SaveFile Load(int slot, string suffix="") => new(File.ReadAllBytes(Path.Combine(dir,slot+suffix)),slot);
        var source=Load(0);
        var chart=source.ReadSeaChart();
        var point=ChartArea.AtPort(179,8);
        Check(point==new ChartArea(624,210,8) && ChartArea.AtPort(129,8)==new ChartArea(484,146,8),
            "東、西兩張圖與原生出港位置不符");
        Check(WorldPorts.Ids.Select(id=>ChartArea.AtPort(id,8)).All(a=>a.X is >=0 and <1024 && a.Y is >=0 and <512),
            "商港、補給港與登陸點出港點必須落在海圖內");
        foreach (var area in new[] { point, new ChartArea(512,110,16), new ChartArea(0,0,4), new ChartArea(1023,511,8) })
        {
            var change=new ExplorationChange.LocalChart(area);
            var bytes=source.WithExploration(change);
            var after=new SaveFile(bytes,0);
            var updated=after.ReadSeaChart();
            CheckArea(chart.First,updated.First,area,0);
            CheckArea(chart.Second,updated.Second,area,512);
            Check(ReferenceEquals(bytes,after.WithExploration(change)) && after.ReadExploration().Ports.SequenceEqual(source.ReadExploration().Ports)
                && after.ReadSeaRoutes().Active.SequenceEqual(source.ReadSeaRoutes().Active),"局部揭霧重複操作及不變對照");
            Reject(()=>source.VerifyExploration(bytes,new ExplorationChange.Chart(true,true)),"誤將局部變更視作整圖全開");
        }
        foreach (var area in new[] { new ChartArea(-1,0,8), new ChartArea(1024,0,8), new ChartArea(10,512,8),
                     new ChartArea(0,0,0), new ChartArea(0,0,int.MaxValue) })
            Reject(()=>source.WithExploration(new ExplorationChange.LocalChart(area)),"超界的局部揭霧");
        Reject(()=>ChartArea.AtPort(99999,16),"未知地點");

        var all=ChartRoutes.All;
        Check(all.Length==61 && all.Select(r=>r.Id).SequenceEqual(Enumerable.Range(1,61)) &&
            all.Select(r=>r.Item).Distinct().Count()==61 && all.All(r=>r.Ports.Length>=2 && r.Ports.All(WorldPorts.Locations.ContainsKey)) &&
            all[17].Name==all[18].Name && all[17].Item!=all[18].Item && all[60].Item==130056,
            "航路圖編號、同名異圖及港口對照");
        var old=Load(3,".old");
        var native=Load(3);
        var before=old.ReadChartStock();
        Check(before.Held.SetEquals([130055]) && native.ReadChartStock().Held.SetEquals([130055,130037]),
            "原生取得東亞貿易航線圖前後的實物");
        var added=new SaveFile(old.WithExploration(new ExplorationChange.GiveChart(37)),3);
        Check(added.ReadChartStock().Held.SetEquals(native.ReadChartStock().Held) &&
            added.ReadGainedItems().SequenceEqual(old.ReadGainedItems().Append(130037)) &&
            added.ReadSeaRoutes().New.SequenceEqual(old.ReadSeaRoutes().New) &&
            added.ReadSeaRoutes().Owned.SequenceEqual(old.ReadSeaRoutes().Owned) && added.Coins==old.Coins,
            "實物與取得索引同步，圖鑑、新航線提示及金錢不變");
        Reject(()=>added.WithExploration(new ExplorationChange.GiveChart(37)),"重複加入唯一航路圖");
        Reject(()=>Load(4).WithExploration(new ExplorationChange.GiveChart(25)),"取得過且已不在背包的圖");
        Reject(()=>old.WithExploration(new ExplorationChange.GiveChart(62)),"非玩家航線");
        var special=new SaveFile(source.WithExploration(new ExplorationChange.GiveChart(56)),0);
        Check(special.ReadChartStock().Held.SetEquals([12007]) && special.ReadSeaRoutes().Active.SequenceEqual(source.ReadSeaRoutes().Active),
            "特殊航線映射不可依航線編號推算");
        // 所有實際樣本都已收錄 61 張，這裡只模擬缺少最後一張的防護與實物加入。
        var raw=Packed.Inflate(File.ReadAllBytes(Path.Combine(dir,"0")),32<<20);
        int Read(int field) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(field));
        int Pointer(int field) => field+Read(field);
        int Field(int table,int index) => table+BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(table-Read(table)+4+2*index));
        int book=Pointer(Field(Pointer(12),40)), maps=Pointer(Field(book,7));
        Check(Read(maps)==61 && Read(Field(Pointer(maps+61*4),0))==61,"圖鑑末筆與預期不符");
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(maps),60);
        var routes=source.ReadSeaRoutes();
        using var writer=new InventoryWriter(raw);
        foreach (var (field,ids) in new[] { (routes.ActiveField,routes.Active), (routes.NewField,routes.New) })
        {
            var retain=ids.Where(id=>id!=61).ToArray();
            writer.BaseStream.Position=writer.Vector(field,retain.Length);
            foreach (int lane in retain) writer.Write(lane);
        }
        var missing=new SaveFile(Packed.Deflate(writer.Finish()),0);
        Reject(()=>missing.WithExploration(new ExplorationChange.Routes([61],false)),"無圖鑑直接啟用");
        var given=new SaveFile(missing.WithExploration(new ExplorationChange.GiveChart(61)),0);
        Check(!given.ReadSeaRoutes().Owned.Contains(61) && !given.ReadSeaRoutes().Active.Contains(61) &&
            given.ReadChartStock().Held.SetEquals([130056]),"加入實物不代替遊戲開通航線與圖鑑");
        Console.WriteLine("通過局部揭霧、跨圖與邊緣像素、61 張航路圖對照、唯一實物與取得紀錄。");
    }

    private static void CheckArea(ChartMask original,ChartMask after,ChartArea area,int offset)
    {
        var initial=new byte[512*512*4];
        var result=new byte[initial.Length];
        original.Image.CopyPixels(initial,512*4,0);
        after.Image.CopyPixels(result,512*4,0);
        int changed=0;
        for (int i=0;i<initial.Length;i+=4)
        {
            int x=offset+i/4%512, y=i/4/512;
            int dx=Math.Abs(x-area.X);
            dx=Math.Min(dx,1024-dx);
            int dy=y-area.Y;
            bool inside=dx*dx+dy*dy<=area.Radius*area.Radius;
            if (inside && initial[i]!=255) changed++;
            for (int n=i;n<i+4;n++)
                Check(result[n]==(inside ? 255 : initial[n]),"指定範圍外像素或半透明通道變更");
        }
        Check(after.Lit-original.Lit==changed && (changed!=0 || original.Png.SequenceEqual(after.Png)),
            "揭霧數量或未選取的原始遮罩位元組不符");
    }
}
