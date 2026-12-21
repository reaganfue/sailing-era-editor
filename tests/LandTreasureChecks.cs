using System;
using System.Collections;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Reflection;

namespace SailingEra;

internal static class LandTreasureChecks
{
    private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("R30.e " + message);
    }

    private static (string Kind, int Id, string Rule, string Detail, int TreasureId)[] Rows(WorldAtlas atlas)
    {
        var property=typeof(WorldAtlas).GetProperty("TreasureSources",Fields);
        Check(property!=null,"大地圖未提供陸地尋寶來源目錄。");
        return ((IEnumerable)property!.GetValue(atlas)!).Cast<object>().Select(source=>
        {
            T Field<T>(string name)=>(T)source.GetType().GetProperty(name,Fields)!.GetValue(source)!;
            return (Field<string>("Kind"),Field<int>("Id"),Field<string>("Rule"),Field<string>("Detail"),Field<int>("TreasureId"));
        }).Where(source=>source.Item1=="陸地尋寶" || source.Item1=="陸地事件").ToArray();
    }

    internal static void Run(string root)
    {
        QuestEventEvidence(root);
        var atlas=DiscoveryCatalog.Current.Atlas;
        Check(atlas.Loaded,"需要相符 Build 的本機大地圖目錄。");
        var rows=Rows(atlas);
        Check(rows.Count(row=>row.Kind=="陸地尋寶")==15 && rows.Select(row=>(row.Kind,row.Id)).Distinct().Count()==rows.Length,
            "陸地地圖尋寶筆數或來源鍵不符。");
        var first=rows.Single(row=>row.TreasureId==95101);
        Check(first is {Kind:"陸地尋寶",Id:3001,Rule:"依事件判定"} && first.Detail.Contains("非洲西南內陸地區") &&
            first.Detail.Contains("地圖 #279") && first.Detail.Contains("0_-6") && first.Detail.Contains("99981") &&
            first.Detail.Contains("十字鎬") && first.Detail.Contains("季節配置 #27902") &&
            first.Detail.Contains("觸發率設定 100") && first.Detail.Contains("wajue_01.asset") &&
            first.Detail.Contains("隨機池未列入") && !atlas.Points.ContainsKey(new(AtlasKind.Treasure,95101)),
            "非洲西南內陸寶物錯接地圖、事件、工具或冒用海圖點。");
        Check(!rows.Any(row=>row.TreasureId is 90101 or 94101),"海上寶物或沉船同號混入陸地來源。");
        Check(rows.Where(row=>row.Kind=="陸地尋寶").All(row=>row.Rule=="依事件判定") &&
            rows.Where(row=>row.Kind=="陸地事件").ToArray() is [{Id:99995,Rule:"可重複",TreasureId:0} ordinary] &&
            ordinary.Detail.Contains("生成點未核對"),"普通挖掘和依事件判定的尋寶來源混用。");

        var bad=new WorldAtlas();
        var loader=typeof(WorldAtlas).GetMethod("LoadLandTreasures",Fields);
        Check(loader!=null,"大地圖缺少陸地來源載入入口。");
        var key=new AtlasKey(AtlasKind.Treasure,95101);
        bad.Entries.Add(key,new(key,"原住民寶箱","","寶物"));
        loader!.Invoke(bad,[Fixture(unknownTarget:false,ambiguous:false,refuse:false)]);
        Check(Rows(bad) is [{Id:3001,TreasureId:95101}],"發現物、無寶物引用的事件或不相符目標被加入寶箱目錄。");
        var missing=new WorldAtlas();
        missing.Entries.Add(key,bad.Entries[key]);
        loader.Invoke(missing,[Fixture(unknownTarget:true,ambiguous:false,refuse:false)]);
        Check(Rows(missing).Length==0,"未載入的目標 ID 以圖格或事件編號代替。");
        var ambiguous=new WorldAtlas();
        ambiguous.Entries.Add(key,bad.Entries[key]);
        loader.Invoke(ambiguous,[Fixture(unknownTarget:false,ambiguous:true,refuse:false)]);
        Check(Rows(ambiguous).Length==0,"同圖多個寶物目標時將單一圖格指派給其中一筆。");
        foreach (var (repeat,rule) in new[]{(0,"可重複"),(1,"單局一次"),(2,"依事件判定"),(9,"未核對")})
        {
            var source=new WorldAtlas();
            source.Load(EventFixture(repeat));
            var result=Rows(source);
            Check(result is [{TreasureId:95101} treasure] && treasure.Rule==rule &&
                treasure.Detail.Contains("種子 #700") && treasure.Detail.Contains("權重 3"),
                $"寶物事件的重複設定 {repeat}、季節種子或無關事件分流錯誤。");
        }
        var refused=new WorldAtlas();
        refused.Load(Fixture(unknownTarget:false,ambiguous:false,refuse:true));
        Check(refused.Loaded && Rows(refused).Length==0 && refused.Entries.ContainsKey(key) &&
            !refused.Sources.Values.SelectMany(routes=>routes).Any(route=>route.Method=="陸地探索") &&
            refused.Issues.Any(x=>x.Contains("陸地尋寶拒讀")),
            "陸地來源拒讀後仍發佈半份資料，或牽連既有寶物目錄。");
        CheckRainbowSource(atlas);
        CheckSavedLandEvents(atlas,root);
        Console.WriteLine("R30.e 陸地尋寶 15 筆、普通挖掘 1 筆，通過事件規則、季節種子、圖格與拒讀對照。");
        Console.WriteLine("R33.b 彩虹寶藏 #21101 通過事件池、隔離八槽、同事件異地圖及畸形陸地紀錄對照。");
    }

    internal static void QuestEventEvidence(string root)
    {
        void Expect(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException("R36 " + message);
        }
        var describe=typeof(WorldCatalog).GetMethod("DescribeLandQuestEvents",BindingFlags.Static|BindingFlags.NonPublic);
        Expect(describe!=null,"攻略缺少陸地完成事件查詢。");
        string Read(SaveFile? file,int id)=>(string)describe!.Invoke(null,[file,id])!;

        var seventh=new WorldVariableChecks.Sample(root,7);
        var file=seventh.FileCopy();
        string recorded=Read(file,1015);
        Expect(recorded.Contains("地圖 #110") && !recorded.Contains("地圖 #198") &&
            recorded.Contains("關聯地點與任務結算另核"),"同號陸地主目標 #198 與完成事件 #110 混用。");
        var sixth=new WorldVariableChecks.Sample(root,6).FileCopy();
        string missing=Read(sixth,1015);
        Expect(missing.Contains("未列入") && !missing.Contains("未完成") && !missing.Contains("未取得") &&
            !missing.Contains("地圖 #198"),"只有同號陸地主目標時誤判事件或任務進度。");
        Expect(Read(null,1015).Contains("未讀"),"當局缺少陸地事件讀值時誤報本槽紀錄。");

        int land=seventh.Table(34);
        int lisbon=seventh.Row(land,0,129);
        int events=seventh.Child(lisbon,1);
        seventh.Set(events+4,1015);
        string multiple=Read(seventh.FileCopy(),1015);
        Expect(multiple.Contains("地圖 #110") && multiple.Contains("地圖 #129") &&
            !multiple.Contains("地圖 #198"),"同號完成事件分布於多張地圖時遺漏或混入主目標。");
        seventh.Set(events,int.MaxValue);
        string refused=Read(seventh.FileCopy(),1015);
        Expect(refused.Contains("未讀") && !refused.Contains("未列入") && !refused.Contains("地圖 #110"),
            "拒讀事件區段時顯示不完整的紀錄或誤判為未列入。");
        Console.WriteLine("R36 陸地事件通過異表同號、跨地圖、未列入、未讀與拒讀對照。");
    }

    private static void CheckSavedLandEvents(WorldAtlas atlas,string root)
    {
        var method=typeof(WorldCatalog).GetMethod("ReadLandTreasureEvents",Fields);
        Check(method!=null,"R33.b 尋寶頁缺少本槽陸地完成事件的讀取入口。");
        TreasureSource Read(SaveFile file)
        {
            var catalog=new WorldCatalog(file,id=>id.ToString());
            return ((IEnumerable<TreasureSource>)method!.Invoke(catalog,[atlas])!).Single(s=>s.Id==21101);
        }

        string path(int slot)=>Path.Combine(root,"PlayerData",slot.ToString());
        var completed=new SaveFile(File.ReadAllBytes(path(7)),7);
        var first=Read(completed);
        Check(first.Detail.Contains("彩虹寶藏 #21101　已列入") && first.Detail.Contains("口哨 #21104　已列入") &&
            first.Detail.Contains("獵物 #18101　未列入"),"R47 同地圖多筆完成與未列入不可互代");
        Check(first.Detail.Contains("地圖 #129　本槽已列入完成事件") &&
            first.Detail.Contains("地圖 #1291　本槽未列入完成事件") &&
            first.Detail.Contains("本次取得未核對") && first.Detail.Contains("刷新週期未核對"),
            "R33.b 本槽事件未按地圖隔離，或完成事件被當成本次取得。");
        for (int slot=0;slot<7;slot++)
        {
            var previous=Read(new SaveFile(File.ReadAllBytes(path(slot)),slot));
            Check(previous.Detail.Contains("口哨 #21104　未列入") && !previous.Detail.Contains("口哨 #21104　已列入"),
                $"R47 槽 {slot} 沿用其他槽的事件狀態");
            Check(previous.Detail.Contains("地圖 #129　本槽未列入完成事件"),
                $"R33.b 槽 {slot} 承襲其他存檔的完成事件。");
        }
        Check(Read(completed).Detail==first.Detail,"R33.b 重新開啟原槽後無法重現完成事件。");
        var bytes=Packed.Inflate(File.ReadAllBytes(path(7)),32*1024*1024);
        int Int(int at)=>BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at,4));
        int Ptr(int at)=>at+Int(at);
        int Field(int row,int column)=>
            row+BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(row-Int(row)+4+column*2,2));
        int vector=Ptr(Field(Ptr(Field(Ptr(12),34)),0));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(vector,4),int.MaxValue);
        var refused=Read(new SaveFile(Packed.Deflate(bytes),7));
        Check(refused.Detail.Contains("口哨 #21104　未核對") && !refused.Detail.Contains("口哨 #21104　未列入"),
            "R47 地圖拒讀誤報未列入");
        Check(!refused.Detail.Contains("本槽已列入完成事件") &&
            !refused.Detail.Contains("本槽未列入完成事件") &&
            refused.Detail.Contains("地圖 #129　完成事件紀錄未核對") &&
            refused.Detail.Contains("陸地完成事件紀錄拒讀") && refused.Detail.Contains("陸地地圖名單超出存檔區段") &&
            refused.Detail.Contains("種子 #1290101"),
            "R33.b 存檔陸地紀錄拒讀後缺少原因、仍宣告取得狀態或中斷已知來源顯示。");
    }

    private static void CheckRainbowSource(WorldAtlas atlas)
    {
        var method=typeof(WorldAtlas).GetMethod("ReadLandTreasureEvents",Fields);
        Check(method!=null,"R33.b 未提供陸地隨機事件的地圖與生成條件。");
        var sources=(IEnumerable<TreasureSource>)method!.Invoke(atlas,[null])!;
        var rainbow=sources.SingleOrDefault(s=>s.Id==21101);
        Check(rainbow is {Kind:"陸地事件",Title:"彩虹寶藏",Rule:"依事件判定",TreasureId:0} &&
            rainbow.Detail.Contains("里斯本 #129") && rainbow.Detail.Contains("地圖 #129") &&
            rainbow.Detail.Contains("季節配置 #12901") && rainbow.Detail.Contains("地形 #1") &&
            rainbow.Detail.Contains("種子 #1290101") && rainbow.Detail.Contains("權重 1") &&
            rainbow.Detail.Contains("固定格未核對") && rainbow.Detail.Contains("刷新週期未核對") &&
            rainbow.Detail.Contains("本次取得未核對") && rainbow.Detail.Contains("地圖 #1291") &&
            rainbow.Detail.Contains("季節配置 #12904") && rainbow.Detail.Contains("入口未核對"),
            "R33.b 彩虹寶藏未分列一般入口與其他地圖設定，或將種子位置、間隔猜為定值。");
        string detail=rainbow!.Detail;
        Check(detail.Contains("高山問號「林中小屋」") && detail.Contains("地形 #4、種子 #1290104") &&
            detail.Contains("兩日後重訪未再觸發") && !detail.Contains("林中小屋 #21111　已列入") &&
            !detail.Contains("林中小屋 #21111　未核對"),"R47.b 缺少高山實測對照或混入彩虹寶藏的同池名單");
        string[] options=["趁火打劫 #11102","破爛的營地 #11105","燻肉 #11101","雜草 #18110","礦洞 #18104",
            "獵物 #18101","百草園 #18106","攔路木 #18105","彩虹寶藏 #21101","口哨 #21104"];
        Check(detail.Contains("里斯本 #129　種子 #1290101　同池事件與本槽完成紀錄") &&
            options.All(name=>detail.Split('\n').Count(l=>l==name+"　未核對")==1) &&
            !detail.Contains("彩虹寶藏 #22101"),"R47 里斯本正權重事件未按原表分列繁中名稱、編號及未知狀態");
        Check(detail.Contains("入口 里斯本 #129　4 欄都引用 #12901") &&
            new[]{1291,10001,10002,10003}.All(id=>detail.Split('\n').Any(line=>
                line.StartsWith($"地圖 #{id}　") && line.Contains("入口未核對　配置共 4 種"))) &&
            detail.Split('\n').Count(line=>line.Contains("同池 10 筆正權重事件"))==1+4*4 &&
            detail.Contains("先看問號的事件名稱") &&
            detail.Contains("權重不代表實際機率") && !detail.Contains("10%"),
            "R42 里斯本的共用配置、另四張圖各四種配置或事件池提示不符。");
        Check(!sources.Any(s=>s.Id is 99995 or 11109 or 22101 or 23101),
            "R33.b 普通挖掘、包中之物或未入池的同名變體混入隨機尋寶來源。");
    }

    private static AtlasTables EventFixture(int repeat)
    {
        var table=Fixture(unknownTarget:false,ambiguous:false,refuse:false);
        return table with
        {
            Rows=root=>root switch {2865184=>[30,31],3311808=>[32],3043988=>[33],_=>table.Rows(root)},
            Number=(row,column)=>(row,column) switch
            {
                (30,0)=>99981,(31,0)=>11111,(30,9)=>repeat,(30,8)=>100,(32,0)=>27902,(33,0)=>700,
                _=>table.Number(row,column)
            },
            Values=(row,column)=>(row,column) switch
            {
                (20,4)=>[27902],(32,2)=>[1],(32,3)=>[700],(33,1)=>[11111,99981],(33,2)=>[20,3],
                _=>table.Values(row,column)
            }
        };
    }

    private static AtlasTables Fixture(bool unknownTarget,bool ambiguous,bool refuse)
    {
        IEnumerable<int> Maps()
        {
            yield return 20;
            if (refuse) throw new InvalidDataException("測試拒讀。");
            yield return 21;
            yield return 22;
        }
        return new(table=>table switch {3211356=>Maps(),3579908=>[10,11,12],38033624=>[13],_=>[]},
            (row,column)=>(row,column) switch
            {
                (10,0)=>3001,(11,0)=>3002,(12,0)=>3003,(10 or 12,1)=>3,(11,1)=>1,
                (10,2)=>unknownTarget?95199:95101,(11 or 12,2)=>95101,(13,0)=>95101,
                (20,0)=>279,(21,0)=>280,(22,0)=>281,(20 or 21 or 22,12)=>99981,_=>0
            }, (_,_)=>"",(row,column)=>(row,column) switch
            {
                (20,14)=>ambiguous?[3001,3003]:[3001],(21,14)=>[3002],_=>[]
            }, (_,column)=>column==11?["0_-6"]:[],new Dictionary<string,string>(),(_,_)=>0);
    }
}
