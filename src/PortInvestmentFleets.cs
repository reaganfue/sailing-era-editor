using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record CommerceCargo(int Id, int Amount, int? Price);
internal sealed record CommerceLog(int Year, int Month, int Port, CommerceCargo[] Sold, CommerceCargo[] Bought);
internal sealed record CommerceFleet(int Index, int Origin, int Destination, CommerceCargo[] Cargo, CommerceLog[] History);

internal sealed partial class SaveFile
{
    internal CommerceFleet[] ReadCommerceFleets(PortInvestment account)
    {
        var root = Table(Pointer(12),54);
        if (account.Commerce == null || !CommerceRows(root).TryGetValue(account.Id,out var entry))
            throw new InvalidDataException("所選商港尚無可查閱的商會。");
        return CommerceFleets(entry.Row,account.Id,new());
    }

    // 讀取與補建投資欄共用同一次表格走訪。列表內的每個相對索引都必須留在該商會資料內。
    private CommerceFleet[] CommerceFleets(int row, int port, SortedSet<int> tables)
    {
        int[] fields = Table(row,28,29);
        int first = row+Size(row), boundary = Pointer(fields[26]);
        int[] Children(int field, int count)
        {
            int vector = Pointer(field,boundary);
            var children = TableVector(field,count).ToArray();
            Require(vector >= first && vector+4+4*children.Length <= boundary,
                "商隊、航線或交易紀錄清單超出商會範圍。");
            return children;
        }
        int[] Child(int item, int shape, int alternative = -1)
        {
            var child = Table(item,shape,alternative);
            Require(item >= first && item+Size(item) <= boundary && tables.Add(item),
                "商隊、航線或交易紀錄超出商會範圍。");
            return child;
        }
        CommerceCargo[] Cargo(int field, int column)
        {
            return Children(field,512).Select(item =>
            {
                // FBFleetCargo 為當前商隊貨品，FBTradeCargo 是交易紀錄的買賣明細。
                bool current = column == 0;
                var data = Child(item,current ? 5 : 4);
                int id = Scalar(item,data[0]), amount = Scalar(item,data[current ? 1 : 3]);
                Require(id > 0 && amount > 0,"商隊貨品編號或數量不符。");
                return new CommerceCargo(id,amount,OptionalInt(item,data,column == 5 ? 1 : 2));
            }).ToArray();
        }
        var result = new List<CommerceFleet>();
        foreach (int fleet in Children(fields[27],64))
        {
            var ship = Child(fleet,4,6);
            int index = OptionalInt(fleet,ship,0) ?? 0;
            Require(ship[1] == 0 && index == result.Count,"商隊編號或欄位順序未核對。");
            int route = Pointer(ship[2]);
            var lane = Child(route,6,8);
            int origin = OptionalInt(route,lane,0) ?? 0, destination = OptionalInt(route,lane,1) ?? 0;
            Require((origin == 0 || origin == port) && (destination == 0 || WorldPorts.Kind(destination) == 1),
                "航線所屬商港未核對。");
            var goods = Cargo(lane[5],0);
            var records = new List<CommerceLog>();
            foreach (int log in Children(ship[3],128))
            {
                var trade = Child(log,6,7);
                int year = Scalar(log,trade[0]), month = Scalar(log,trade[1]), target = Scalar(log,trade[2]);
                Require(year > 0 && month is >= 1 and <= 12 && WorldPorts.Kind(target) == 1 &&
                    Children(trade[3],512).Length == 0,"交易紀錄日期、港口或庫存欄尚未核對。");
                records.Add(new(year,month,target,Cargo(trade[4],4),Cargo(trade[5],5)));
            }
            result.Add(new(index,origin,destination,goods,records.ToArray()));
        }
        return result.ToArray();
    }
}
