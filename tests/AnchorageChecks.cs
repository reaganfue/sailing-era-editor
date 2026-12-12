using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SailingEra;

internal static class AnchorageChecks
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException($"港外下錨驗收失敗，{reason}");
    }
    private static void Reject(Action action,string reason)
    {
        try { action(); }
        catch(InvalidDataException) { return; }
        throw new InvalidDataException($"未攔截{reason}");
    }

    internal static void Catalog()
    {
        var places=WorldPorts.Locations.Values.ToArray();
        Check(places.Length==186 && places.Count(x=>x.Kind==1)==153 && places.Count(x=>x.Kind==2)==16 &&
            places.Count(x=>x.Kind==3)==17, "三種地點數不符");
        Check(places.Where(x=>x.Kind==1).All(x=>x.Facilities.Contains(2) && x.Facilities.Contains(3)) &&
            places.Where(x=>x.Kind==2).All(x=>x.Facilities is [1]) &&
            places.Where(x=>x.Kind==3).All(x=>x.Facilities is [0]), "設施越界");
        Check(WorldPorts.Name(267)==WorldPorts.Name(2671) && WorldPorts.Kind(267)==1 && WorldPorts.Kind(2671)==2,
            "同名商港與補給港須以 ID 分辨");
        Check(WorldPorts.Facilities(212).Contains("酒樓") && WorldPorts.Facilities(254)=="碼頭" &&
            WorldPorts.Kind(-1)==0 && places.Select(x=>(x.X,x.Z)).Distinct().Count()==185,
            "在地稱呼、地點功能或出口位置");
        Check(WorldPorts.Locations[175] is { Sea:9, X:16204, Z:4539 } &&
            WorldPorts.Locations[191].Sea==7 && WorldPorts.Locations[179].Sea==8,"海域不得直接沿用港口分區");
    }

    internal static void Run(string root)
    {
        Catalog();
        int sea=0,port=0;
        bool allDestinations=false;
        for(int slot=0;slot<8;slot++)
        foreach(var suffix in new[]{"",".old"})
        {
            string path=Path.Combine(root,"PlayerData",slot+suffix);
            if(!File.Exists(path)) continue;
            var bytes=File.ReadAllBytes(path);
            var file=new SaveFile(bytes,slot);
            if(file.Port!=0)
            {
                Reject(()=>file.WithAnchorage(212),"從港內直接移動");
                port++;
                continue;
            }
            sea++;
            var current=file.ReadAnchorage();
            var before=file.ReadExploration();
            byte[] Move(int destination)
            {
                var dest=WorldPorts.Locations[destination];
                var result=file.WithAnchorage(destination);
                var loaded=new SaveFile(result,file.Slot);
                var state=loaded.ReadAnchorage();
                var after=loaded.ReadExploration();
                Check(state is { Auto:false, Anchored:true, Nodes:0 } && state.Sea==dest.Sea &&
                    state.X==dest.X && state.Z==dest.Z && state.ShipCount==current.ShipCount,$"地點 #{destination} 的位置與收帆");
                // 清空自動航行後，目的港的介面保護會解除，探索與圖鑑紀錄應保持原狀。
                Check(loaded.Port==0 && loaded.Date==file.Date && loaded.Coins==file.Coins &&
                    after.Stayed.SequenceEqual(before.Stayed) && after.Discovered.SequenceEqual(before.Discovered) &&
                    after.Ports.Select(p=>p with { Lock=null }).SequenceEqual(before.Ports.Select(p=>p with { Lock=null })),
                    $"地點 #{destination} 不得提前入港、改變發現或進度");
                Check(result.AsSpan().SequenceEqual(loaded.WithAnchorage(destination)), $"地點 #{destination} 重試不應重寫");
                return result;
            }
            int id=slot switch { 0=>2671, 7=>270, _=>212 };
            var moved=Move(id);
            if (slot==7 && suffix=="")
            {
                Parallel.ForEach(WorldPorts.Locations.Keys.Where(k=>k!=id),
                    new ParallelOptions { MaxDegreeOfParallelism=3 }, k=>Move(k));
                allDestinations=true;
            }
            var read=new SaveFile(moved,slot);
            Reject(()=>file.WithAnchorage(-1),"不存在的地點");
            Reject(()=>file.VerifyAnchorage(moved,101),"另一個目的地");
            Reject(()=>file.VerifyAnchorage(read.WithCoins(read.Coins==1 ? 2 : 1),id),"額外金額變動");
        }
        Check(sea==4 && port==11 && allDestinations,"需有第 7 槽在內的 4 份海上存檔與 11 份港內存檔");
        Console.WriteLine("通過第 7 槽逐一移動至 153 商港、16 補給港及 17 登陸點，核對下錨、未入港和探索紀錄。另核對 4 份海上槽、原航線清除、同名港及 11 份港內槽攔截。");
    }
}
