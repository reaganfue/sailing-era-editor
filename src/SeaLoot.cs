using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // Build 12609440。根欄 45 的 SeaFlotages 保存當次漂流實例，與藏寶圖編號無關。
    internal TreasureSource[] ReadSeaLoot(AtlasProgress? progress=null)
    {
        var root=Table(Pointer(12),54);
        if (root[45]==0) return [];
        int end=Pointer(root[43]),start=Pointer(root[45],end);
        var intervals=new List<(int Start,int End)>();
        var marked=new HashSet<int>();
        var vtables=new HashSet<int>();
        int remaining=end-start;
        void Mark(int at,int length)
        {
            Require(at>=start && length>0 && at<=end-length && length<=remaining && marked.Add(at),
                "海上漂流戰利品的區段越界或重複。");
            intervals.Add((at,at+length));
            remaining-=length;
        }
        int[] ReadTable(int row,int columns,int alternative=-1)
        {
            Require(row>=start && row<=end-4,"海上漂流戰利品的資料表越界。");
            var fields=Table(row,columns,alternative);
            int[] used=fields.Where(field=>field!=0).ToArray();
            Require(used.Distinct().Count()==used.Length,"海上漂流戰利品的欄位位置重複。");
            Mark(row,Size(row));
            int index=Vtable(row),length=Short(index);
            // FlatBuffers 可共用位於其他區段的 vtable。實際列與向量仍須在本區段內。
            if (index<end && index+length>start && vtables.Add(index)) Mark(index,length);
            return fields;
        }
        int Value(int row,int field)=>field==0?0:Scalar(row,field);
        IEnumerable<int> Rows(int owner,int field)
        {
            if (field==0) yield break;
            Scalar(owner,field);
            int vector=Pointer(field,end),count=Int(vector);
            Require(vector>=owner+Size(owner) && count>=0 && count<=(end-vector-4)/4,
                "海上漂流戰利品的向量長度異常。");
            int length=4+count*4;
            Mark(vector,length);
            for (int i=0;i<count;i++)
            {
                int child=Pointer(vector+4+i*4,end);
                Require(child>=vector+length,"海上漂流戰利品與向量重疊。");
                yield return child;
            }
        }
        string Stock(int owner,int field,bool cargo)
        {
            string label=cargo?"貨品":"物品";
            var entries=new List<(int Id,int Count)>();
            foreach (int row in Rows(owner,field))
            {
                ReadTable(row,3);
                var item=ReadBagEntry(row);
                entries.Add((item.Id,item.Count));
            }
            string header=$"{label} {entries.Count} 格";
            if (entries.Count==0) return header;
            var atlas=DiscoveryCatalog.Current.Atlas.Entries;
            return header+"　"+string.Join("、",entries.GroupBy(e=>e.Id).Select(g=>
            {
                string name=atlas.TryGetValue(new(AtlasKind.Item,g.Key),out var entry) && entry.Name.Length>0?
                    entry.Name:$"{label} #{g.Key}";
                string remainingText=$"{name} × {g.Sum(e=>(long)e.Count)}";
                if (progress==null) return remainingText;
                var stock=progress.Stock.GetValueOrDefault(g.Key);
                long? held=cargo?stock?.Cargo:stock?.Bag;
                bool unread=progress.Errors.ContainsKey(AtlasKind.Item) ||
                    (cargo?progress.CargoError:progress.BagError)!=null;
                string count=unread || stock!=null && held==null?"未讀":(held??0).ToString();
                return $"{remainingText}（本槽{(cargo?"船艙":"背包")} {count}）";
            }));
        }

        var list=ReadTable(start,1,0);
        if (list.Length==0) return [];
        (DateOnly Day,int Total)? clock=null;
        try { clock=WorldClock(); }
        catch (Exception ex) when (ex is System.IO.InvalidDataException or ArgumentOutOfRangeException)
        { /* 時間區段拒讀時，其他漂流包欄位仍可獨立查閱。 */ }
        AnchorageState? ship=null;
        if (Port==0)
        {
            try { ship=ReadAnchorage(); }
            catch (System.IO.InvalidDataException) { /* 旗艦位置無法核對時只列漂流包座標。 */ }
        }
        var result=new List<TreasureSource>();
        var locations=new List<(int Index,string Degree,float X,float Z)>();
        foreach (int row in Rows(start,list[0]))
        {
            // FBFlotageData 的 PosX、PosZ 和 CreatedDay 分別存於欄 3、4、5。
            var fields=ReadTable(row,6);
            int money=Value(row,fields[0]),day=Value(row,fields[5]);
            float x=BitConverter.Int32BitsToSingle(Value(row,fields[3]));
            float z=BitConverter.Int32BitsToSingle(Value(row,fields[4]));
            Require(money>=0 && day>=0 && float.IsFinite(x) && float.IsFinite(z),
                "海上漂流戰利品的金幣、遊戲日或座標無效。");
            string position=fields[3]!=0 && fields[4]!=0?SailingCoordinates.Format(x,z):"";
            string dayText=fields[5]!=0?$"建立於累計遊戲日 {day}":"建立日未記錄";
            string saveDate=clock is { } stamp
                ? FormattableString.Invariant($"存檔 {stamp.Day:yyyy-MM-dd}／累計遊戲日 {stamp.Total}")
                : "存檔日期未核對";
            string age=fields[5]!=0 && clock is { } time && day<=time.Total
                ? $"建立後 {time.Total-day} 日"
                : "建立後日數未核對";
            var detail=new List<string> {dayText+"　·　金幣 "+Game.Number(money)};
            detail.Add($"{saveDate}　·　{age}");
            detail.Add("包內剩餘　"+Stock(row,fields[1],false));
            detail.Add("包內剩餘　"+Stock(row,fields[2],true));
            detail.Add("部分拾取後仍能搜刮剩餘物品。持有同種物品無法證明是從這一包取得。");
            if (position.Length>0 && ship!=null)
            {
                // 同航線規劃，換日線兩側取較近的東西向差值。
                double dx=Math.IEEERemainder((double)x-ship.X,131072),dz=(double)z-ship.Z;
                if (dx==0 && dz==0) detail.Add("與存檔旗艦位置重合");
                else
                {
                    string[] bearings=["北","東北","東","東南","南","西南","西","西北"];
                    int sector=(int)Math.Round(Math.Atan2(dx,dz)*4/Math.PI);
                    detail.Add($"圖上位於存檔旗艦的{bearings[(sector+8)%8]}方");
                }
            }
            detail.Add("靠近後選「搜刮」，可逐件拾取或「全部拾取」。同座標請對照金額和物品，這裡只列存檔時的內容。");
            detail.Add("長崎外海實測，三包未撿時在建立後第 16 日消散，部分拾取未延後消散。");
            detail.Add("同組重測，西北包全部拾取後立即消失，另兩包仍在第 16 日消散。消失不代表已取得。");
            detail.Add("AI 生成未確認 · 刷新間隔未核對 · 本次拾取未核對");
            detail.Add(position.Length>0?
                FormattableString.Invariant($"存檔位置 {position}（X {x:R}、Z {z:R}）"):"存檔位置未核對。");
            int number=result.Count+1;
            if (position.Length>0) locations.Add((result.Count,position,x,z));
            result.Add(new("漂流戰利品",number,$"漂流戰利品 {number}","當次實例",string.Join("\n",detail)));
        }
        int boundary=start;
        foreach (var interval in intervals.OrderBy(p=>p.Start))
        {
            Require(interval.Start>=boundary,"海上漂流戰利品的資料區段重疊。");
            boundary=interval.End;
        }
        // 整度僅用來提醒玩家。即使 X、Z 完全重合，仍逐包保留原向量順序和內容。
        foreach (var degree in locations.GroupBy(p=>p.Degree))
        {
            int count=degree.Count();
            if (count<2) continue;
            foreach (var point in degree.GroupBy(p=>(p.X,p.Z)))
            {
                string hint=point.Count()>1?$"含本包共 {point.Count()} 包精確位置重合，請對照金幣與包內剩餘。":
                    "本包與其他包精確位置不同，請對照 X、Z。";
                foreach (var p in point)
                {
                    var source=result[p.Index];
                    result[p.Index]=source with {Detail=$"{degree.Key} 同整度共 {count} 包，{hint}\n"+source.Detail};
                }
            }
        }
        return result.ToArray();
    }
}
