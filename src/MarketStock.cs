using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record MarketStock(int Port, int Item, int Amount, int Storage, int Output)
{
    internal string? Protection => Amount < 0 ? "負數紀錄，保留原值" :
        Storage <= 0 ? "無基礎儲量" : Amount >= Storage ? "已達基礎儲量" : null;
}

internal sealed partial class SaveFile
{
    private sealed record MarketRecord(MarketStock Stock, int PointerField, int Table, int Amount);

    // 同版 FBGoodsData.Parent 的 PointPropertys 順序為 1、5、2、4、3。
    // EGoodsPropertyType.AmountLimit = 4，Output = 3。兩者是基礎值，不含城市與商會效果。
    private (int Storage, int Output) MarketLimits(int owner, int end, SortedSet<int>? tables = null)
    {
        int[] data = Table(owner,6);
        Require(Size(owner) == 28 && data.Select((p,i) => p == owner+4+4*i).All(b => b),
            "交易所貨物屬性表位置不符。");
        int list = Pointer(data[2],end), after = Pointer(data[1],end);
        Require(list == owner+40 && Int(list) == 5 && Pointer(data[0],end) == after+4 &&
            Int(after) == 0 && Int(after+4) == 0, "交易所屬性清單不符。");
        for (int q=3; q<=5; q++)
            Require(Pointer(data[q],end) == owner+48-4*q && Int(owner+48-4*q) == 0,
                "交易所貨物含未核對的附加屬性。");
        int[] types = [1,5,2,4,3];
        int storage = 0, output = 0, boundary = after;
        tables?.Add(owner);
        for (int j=0; j<types.Length; j++)
        {
            int point = Pointer(list+4+4*j,boundary);
            int[] value = Table(point,1,3);
            int key = Pointer(value[0],boundary);
            var property = Table(key,2);
            Require(point >= list+24 && point+Size(point) == key && value[0] == point+4 &&
                Size(key) == 12 && key+12 == boundary && property[0] == key+4 && property[1] == key+8 &&
                Int(key+4) == types[j] && Int(key+8) == 1, "交易所貨物屬性編號不符。");
            if (value.Length == 3)
            {
                Require(j >= 3 && Size(point) == 16 && value[1] == point+8 && value[2] == point+12 &&
                    Int(point+8) > 0 && Int(point+8) == Int(point+12),"交易所基礎值與原始值不符。");
                if (j == 3) storage = Int(point+8);
                else output = Int(point+8);
            }
            else Require(Size(point) == 8,"交易所貨物的空屬性位置不符。");
            tables?.Add(point);
            tables?.Add(key);
            boundary = point;
        }
        Require(boundary == list+24 && (storage == 0) == (output == 0), "交易所儲量或產量未核對。");
        return (storage,output);
    }

    // 同一交易所的資金與商品分欄，先核對商港及各向量的區段。
    private IEnumerable<(int Row, int[] Fields, int Port, int End)> MarketTables()
    {
        int[] root = Table(Pointer(12),54);
        int parent = Pointer(root[15]), end = Pointer(root[14]);
        var markets = Table(parent,1);
        int ports = Pointer(markets[0],end);
        Require(markets[0] == parent+4 && ports == parent+Size(parent) && Int(ports) == 153,
            "交易所清單與本版商港數量不符。");
        var seen = new HashSet<int>();
        foreach (int market in TableVector(markets[0],153))
        {
            var fields = Table(market,9,10);
            int port = Scalar(market,fields[0]);
            Require(market+Size(market) <= end && seen.Add(port) && WorldPorts.Kind(port) == 1,
                "交易所港口重複或並非商港。");
            int prices = Pointer(fields[8],end), keys = Pointer(fields[7],end), offers = Pointer(fields[6],end);
            int goods = Pointer(fields[5],end);
            Require(prices == market+Size(market) && Int(prices) is >= 0 and <= 177 && Int(prices) == Int(keys) &&
                keys == prices+4+4*Int(prices) && offers == keys+4+4*Int(keys) && Int(offers) is > 0 and <= 177 &&
                goods == offers+4+4*Int(offers) && Int(goods) == 177 && goods+4+177*4 <= end,
                "交易所價格與販售清單不符。");
            yield return (market,fields,port,end);
            end = market;
        }
    }

    // 每港 DicGoods 均有 177 筆。只讀取已列入該港 ListGoodsMarket 的商品，不把價格資料當成在售庫存。
    private MarketRecord[] MarketRecords()
    {
        int tail = ExplorationTail(Table(Pointer(12),54));
        var records = new List<MarketRecord>();
        foreach (var (_,fields,port,end) in MarketTables())
        {
            var sold = ExplorationIds(fields[6]).ToHashSet();
            var ids = new HashSet<int>();
            int limit = end, reference = Pointer(fields[5],end);
            foreach (int row in TableVector(fields[5],177))
            {
                reference += 4;
                var item = Table(row,11);
                int id = Scalar(row,item[1]);
                bool added = row > tail;
                Require((added ? Vtable(row) >= tail+4 && Int(Vtable(row)-4) == reference :
                    row+Size(row) <= limit) && item[0] == row+4 && item[1] == row+8 && Int(row+4) == port &&
                    id > 0 && ids.Add(id), "交易所貨物編號、港口或資料邊界不符。");
                if (sold.Remove(id))
                {
                    int size = item[5] == 0 ? 24 : 28;
                    Require(Size(row) == size && item[2] == 0 && item[3] == 0 && item[4] == row+12 &&
                        (item[5] == 0 || item[5] == row+16) && item[6] == 0 && item[7] == 0 && item[8] == 0 &&
                        item[9] == row+size-8 && item[10] == row+size-4 && Pointer(item[10]) == row+size,
                        "交易所庫存欄位未核對。");
                    var (storage,output) = MarketLimits(row+size,added ? raw.Length : limit);
                    records.Add(new(new(port,id,OptionalInt(row,item,5) ?? 0,storage,output),reference,row,item[5]));
                }
                if (!added) limit = row;
            }
            Require(sold.Count == 0,"交易所販售清單內有未對應商品。");
        }
        return records.ToArray();
    }

    internal MarketStock[] ReadMarketStock() => MarketRecords().Select(r => r.Stock).ToArray();

    private void AddMarketAmount(InventoryWriter writer, MarketRecord record)
    {
        int originalRow = record.Table, owner = originalRow+24;
        var tables = new SortedSet<int>();
        MarketLimits(owner,raw.Length,tables);
        writer.Write(record.PointerField);
        int row = writer.BeginTable(28,4,8,0,0,12,16,0,0,0,20,24);
        writer.Point(record.PointerField,row);
        writer.Write(At(originalRow+4,12));
        writer.Write(record.Stock.Storage);
        writer.Write(At(originalRow+16,8));
        // 原 Parent 的內容與子表相對位置不變，保留各自共用的 vtable。
        int delta = writer.Position-owner, cursor = owner;
        foreach (int table in tables)
        {
            writer.Write(At(cursor,table-cursor));
            writer.Write(table+delta-Vtable(table));
            cursor = table+4;
        }
        int end = Pointer(owner+4)+4;
        writer.Write(At(cursor,end-cursor));
    }

    private byte[] BuildMarketRefill(MarketStock[] targets)
    {
        Require(targets.Length > 0 && targets.Select(t => t.Port).Distinct().Count() == 1 &&
            targets.Select(t => t.Item).Distinct().Count() == targets.Length,"請選擇同一商港且不重複的商品。");
        var rows = MarketRecords().Where(r => targets.Contains(r.Stock)).ToArray();
        Require(rows.Length == targets.Length && rows.All(r => r.Stock.Protection == null),
            "商品不在售、已達基礎儲量或存檔已有變動。");
        var copy = (byte[])raw.Clone();
        foreach (var record in rows.Where(r => r.Amount != 0))
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(record.Amount),record.Stock.Storage);
        if (rows.All(r => r.Amount != 0)) return copy;
        using var writer = new InventoryWriter(copy);
        foreach (var record in rows.Where(r => r.Amount == 0)) AddMarketAmount(writer,record);
        return writer.Finish();
    }

    internal byte[] WithMarketRefill(MarketStock[] targets)
    {
        var candidate = Packed.Deflate(BuildMarketRefill(targets));
        VerifyMarketRefill(candidate,targets);
        return candidate;
    }

    internal void VerifyMarketRefill(byte[] candidate, MarketStock[] targets)
    {
        var read = new SaveFile(candidate,Slot);
        var expected = ReadMarketStock().Select(t => targets.Contains(t) ? t with { Amount = t.Storage } : t);
        Require(read.raw.AsSpan().SequenceEqual(BuildMarketRefill(targets)) &&
            read.ReadMarketStock().SequenceEqual(expected) && read.Coins == Coins,
            "交易所原始庫存或其他存檔資料與預覽不符。");
    }
}
