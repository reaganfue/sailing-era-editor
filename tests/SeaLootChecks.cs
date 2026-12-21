using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using SailingEra;

internal static class SeaLootChecks
{
    internal static void Run(string root)
    {
        string path=Path.Combine(root,"PlayerData","7");
        if (!File.Exists(path))
        {
            Console.WriteLine("未執行 R30.d 漂流戰利品檢查，缺隔離第 7 槽。");
            return;
        }
        byte[] source=File.ReadAllBytes(path);
        byte[] unpacked=Packed.Inflate(source,32*1024*1024);
        int Int(int at)=>BinaryPrimitives.ReadInt32LittleEndian(unpacked.AsSpan(at,4));
        int Field(int row,int n)
        {
            int fields=row-Int(row);
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(unpacked.AsSpan(fields+4+2*n,2));
            return offset==0?0:row+offset;
        }
        int Follow(int at)=>at+Int(at);
        int sea=Field(Follow(12),45);
        var sample=new SaveFile(source,7);
        static TreasureSource[] Read(SaveFile file)=>file.ReadSeaLoot();
        void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException("R30.d "+message);
            Console.WriteLine("R30.d "+message+" 通過");
        }
        if (sea==0)
        {
            Check(Read(sample).Length==0,"根欄省略回空");
            Console.WriteLine("未執行 R30.d 三包戰利品檢查，此副本無海上實例。");
            return;
        }
        int vector=Follow(Field(Follow(sea),0));
        if (Int(vector)!=3 || Int(Field(Follow(vector+4),0))!=6904)
        {
            Console.WriteLine("未執行 R30.d 三包戰利品檢查，此副本與指定樣本不同。");
            return;
        }
        var rows=Read(sample);
        Check(rows.Select(r=>r.Id).SequenceEqual([1,2,3]) &&
            rows.All(x=>x.Kind=="漂流戰利品" && x.Rule=="當次實例" && x.TreasureId==0),
            "三包分列，各自保有實例身分");
        Check(rows[0].Detail.Contains("6,904") && rows[1].Detail.Contains("4,080") &&
            rows[2].Detail.Contains("3,363") && rows.All(x=>x.Detail.Contains("9421")),
            "各包金幣與遊戲日");
        Check(rows[0].Detail.Contains("E130,N32") && rows.Skip(1).All(x=>x.Detail.Contains("E129,N32")),
            "原始 float X、Z 經共用轉換");
        Check(!rows[0].Detail.Contains("同整度") && rows.Skip(1).All(x=>x.Detail.Contains("E129,N32 同整度共 2 包") &&
            x.Detail.Contains("精確位置不同")) && rows.All(x=>x.Detail.Contains("部分拾取未延後") &&
            x.Detail.Contains("AI 生成未確認")),"R46 不同位置的同整度實例，消散與生成分開");
        Check(rows[0].Detail.Contains("物品 0 格") && rows.Skip(1).All(x=>x.Detail.Contains("物品 1 格")) &&
            rows.All(x=>x.Detail.Contains("貨品 3 格")), "物品、貨品分列");
        Check(rows[1].Detail.Contains("眼罩 × 1") && rows[1].Detail.Contains("天鵝絨 × 3") &&
            rows[2].Detail.Contains("棉服 × 1") && rows[2].Detail.Contains("金製工藝品 × 3") &&
            rows[1].Detail.Contains("存檔旗艦的西北方") && rows[2].Detail.Contains("存檔旗艦的東南方") &&
            rows.All(x=>x.Detail.Contains("搜刮") && x.Detail.Contains("逐件拾取") && x.Detail.Contains("全部拾取")),
            "R37.a 同座標的兩包能以旗艦方位、物品與貨品辨認，列出遊戲內拾取方法");
        Check(rows.All(x=>x.Detail.Contains("長崎外海") && x.Detail.Contains("建立後第 16 日") &&
            x.Detail.Contains("消失不代表已取得") && !x.Detail.Contains("下次刷新")),
            "R37.a 未拾取消散只提供同版觀察，不推算週期");
        var inventory=sample.ReadAtlasProgress();
        Check(rows.All(x=>x.Detail.Contains("西北包全部拾取") && x.Detail.Contains("另兩包") &&
            x.Detail.Contains("本次拾取未核對") && x.Detail.Contains("刷新間隔未核對")),
            "R46.b 整包實驗未與另兩包消散及本次取得分開");
        inventory.CargoError="貨艙拒讀";
        var unknown=sample.ReadSeaLoot(inventory)[1].Detail;
        Check(unknown.Contains("天鵝絨 × 3（本槽船艙 未讀）") && unknown.Contains("眼罩 × 1（本槽背包 0）"),
            "R41 單一容器拒讀保留另一邊與包內原量");
        inventory.CargoError=null;
        inventory.Stock[22111]=new(null,null,false);
        Check(sample.ReadSeaLoot(inventory)[1].Detail.Contains("天鵝絨 × 3（本槽船艙 未讀）"),
            "R41 個別數量空值不能當成持有零件");
        inventory.Errors[AtlasKind.Item]="物品拒讀";
        Check(sample.ReadSeaLoot(inventory)[1].Detail.Contains("眼罩 × 1（本槽背包 未讀）"),
            "R41 物品拒讀不影響漂流包明細");
        var withoutShip=Read(Change(Field(Follow(Field(Follow(12),21)),0),0));
        Check(withoutShip.Length==3 && withoutShip.All(x=>!x.Detail.Contains("存檔旗艦")) &&
            withoutShip[1].Detail.Contains("E129,N32"),"R37.a 旗艦位置拒讀仍保留戰利品位置，不顯示方位");
        var empty=new SaveFile(File.ReadAllBytes(Path.Combine(root,"PlayerData","0")),0);
        Check(Read(empty).Length==0,"根欄省略回空");

        int first=Follow(vector+4),cargo=Follow(Field(first,2));
        SaveFile Change(int at,int value)
        {
            byte[] changed=(byte[])unpacked.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(at,4),value);
            return new SaveFile(Packed.Deflate(changed),7);
        }
        var across=Read(Change(Field(first,3),BitConverter.SingleToInt32Bits(-65500)))[0];
        Check(across.Detail.Contains("W180,N32") && across.Detail.Contains("存檔旗艦的東方"),
            "R37.a 長崎向東跨換日線接近西經 180 度，與航線規劃同向");
        Check(Read(Change(vector,0)).Length==0,"已存在的空向量回空");
        void Reject(int at,int value,string label)
        {
            var corrupted=Change(at,value);
            bool refused=false;
            try { Read(corrupted); }
            catch (InvalidDataException) { refused=true; }
            Check(refused,label);
        }
        Reject(vector,int.MaxValue,"拒讀超出區段的向量長度");
        int end=Follow(Field(Follow(12),43));
        Reject(cargo+4,end-cargo-4,"拒讀跳入相鄰根欄的貨品位址");
        Reject(Field(first,3),BitConverter.SingleToInt32Bits(float.NaN),"拒讀非有限座標");
        Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(source),"原隔離槽逐位元組一致");

        Check(rows.All(row=>row.Detail.Contains("建立於累計遊戲日 9421") &&
            row.Detail.Contains("存檔 1478-10-19／累計遊戲日 9423") &&
            row.Detail.Contains("建立後 2 日") && row.Detail.Contains("刷新間隔未核對") &&
            row.Detail.Contains("本次拾取未核對")), "R33.a 三包的建立日與存檔日分列，不推算刷新或拾取");
        var sameCoordinate=(byte[])unpacked.Clone();
        int second=Follow(vector+8);
        foreach (int column in new[]{3,4})
            BinaryPrimitives.WriteInt32LittleEndian(sameCoordinate.AsSpan(Field(second,column),4),Int(Field(first,column)));
        var sameRows=Read(new SaveFile(Packed.Deflate(sameCoordinate),7));
        Check(sameRows.Length==3 && sameRows[0].Detail.Split('\n').Last()==sameRows[1].Detail.Split('\n').Last() &&
            sameRows[0].Id!=sameRows[1].Id, "R33.a 完全同座標仍保留不同漂流包");
        Check(sameRows.Take(2).All(x=>x.Detail.Contains("E130,N32 同整度共 2 包") &&
            x.Detail.Contains("精確位置重合") && !x.Detail.Contains("精確位置不同")) &&
            !sameRows[2].Detail.Contains("同整度"),"R46 完全重合改用內容辨識，換組沒有殘留");
        var mixed=(byte[])unpacked.Clone();
        foreach (int column in new[]{3,4})
            BinaryPrimitives.WriteInt32LittleEndian(mixed.AsSpan(Field(first,column),4),Int(Field(second,column)));
        var neighbors=Read(new SaveFile(Packed.Deflate(mixed),7));
        Check(neighbors.All(x=>x.Detail.Contains("E129,N32 同整度共 3 包")) &&
            neighbors.Take(2).All(x=>x.Detail.Contains("含本包共 2 包精確位置重合")) &&
            neighbors[2].Detail.Contains("本包與其他包精確位置不同"),"R46 三包同整度僅前兩包重合");

        Check(Read(Change(Field(first,5),9423))[0].Detail.Contains("建立後 0 日"),
            "R33.a 同日建立確實顯示 0 日");
        var later=Read(Change(Field(first,5),9424))[0].Detail;
        Check(later.Contains("建立於累計遊戲日 9424") && later.Contains("建立後日數未核對"),
            "R33.a 建立日晚於存檔保留原值，不推算負日差");
        int clock=Follow(Field(Follow(12),25));
        var withoutClock=Read(Change(Field(clock,3),-1));
        Check(withoutClock.Length==3 && withoutClock.All(row=>row.Detail.Contains("建立後日數未核對") &&
            row.Detail.Contains("存檔位置")), "R33.a 日期拒讀仍可讀取漂流包位置");
        FloatingProgress(root);
    }

    private static void FloatingProgress(string root)
    {
        static void Check(bool condition,string message)
        {
            if (!condition) throw new InvalidOperationException("R33.a "+message);
        }
        byte[] Bytes(int slot)=>File.ReadAllBytes(Path.Combine(root,"PlayerData",slot.ToString()));
        static System.Collections.Generic.IReadOnlyDictionary<int,SeaFloatingProgress> Read(SaveFile file)=>
            file.ReadSeaFloatingProgress();
        var early=Read(new SaveFile(Bytes(0),0));
        var later=Read(new SaveFile(Bytes(7),7));
        Check(early.Count==89 && early[10101] is {ListedForGeneration:true,ContentRecord:false} &&
            early[10079] is {ListedForGeneration:true,ContentRecord:true},
            "第 0 槽的生成與內容名單按 ID 各自判讀。");
        Check(later.Count==91 && !later.ContainsKey(10101) &&
            later[10109] is {ContentRecord:true,ListedForGeneration:false} && later[10110].ContentRecord &&
            later[10110].Describe().Contains("本次拾取未核對"),
            "第 7 槽的內容鍵及空內容記錄不能證明生成或已拾取，亦不得借用第 0 槽。");
        Check(later.Values.All(row=>!row.CollectionRecord && !row.LoggedByLookout),
            "空拾取和瞭望名單不得從生成或內容推導取得。");

        byte[] original=Bytes(7);
        byte[] raw=Packed.Inflate(original,32*1024*1024);
        int Int(int at)=>BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at,4));
        void Set(int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(at,4),value);
        int Field(int row,int column)
        {
            int index=row-Int(row);
            return row+BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(index+4+2*column,2));
        }
        int Follow(int field)=>field+Int(field);
        int rootRow=Follow(12), table=Follow(Field(rootRow,46)), generated=Follow(Field(table,4));
        int shortened=Int(generated)-4, newVectors=generated+4+4*shortened;
        Set(generated,shortened);
        Set(Field(table,0),newVectors-Field(table,0));
        Set(newVectors,1);
        Set(newVectors+4,10109);
        Set(Field(table,1),newVectors+8-Field(table,1));
        Set(newVectors+8,1);
        Set(newVectors+12,10003);
        var synthetic=Read(new SaveFile(Packed.Deflate(raw),7));
        Check(synthetic[10109] is {CollectionRecord:true,LoggedByLookout:false} &&
            synthetic[10003] is {LoggedByLookout:true,CollectionRecord:false} &&
            synthetic[10109].Describe().Contains("本次拾取未核對"),
            "各名單只認自己的 ID，歷史拾取不套用至目前實例。");
        int contentValues=Follow(Field(table,3));
        Set(contentValues+4,Follow(Field(rootRow,45))-(contentValues+4));
        bool refused=false;
        try { _=Read(new SaveFile(Packed.Deflate(raw),7)); }
        catch (InvalidDataException) { refused=true; }
        Check(refused,"內容指向相鄰漂流包區段時拒讀。");
        Check(original.AsSpan().SequenceEqual(Bytes(7)),"隔離存檔沒有被寫回。");
        Console.WriteLine("R33.a 通過漂浮補給四份存檔名單、跨槽、空內容及相鄰漂流包拒讀。");
    }
}
