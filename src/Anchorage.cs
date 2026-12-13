using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record AnchorageState(int Sea, float X, float Z, int ShipCount, bool Auto, int Nodes, bool Anchored);

internal sealed partial class SaveFile
{
    // 只處理已在海上的主角艦隊。入港槽另有共用索引、設施與出航流程，不能只清掉當港。
    internal AnchorageState ReadAnchorage() => AnchorageFields(null, null);

    private AnchorageState AnchorageFields(byte[]? copy, WorldPorts.Place? target)
    {
        Require(Port == 0, "請在遊戲先出港，於海上另存手動槽。移動不會替玩家辦理出港或入港。");
        var root = Table(Pointer(12),54);
        int port = Pointer(root[3]), sea = Pointer(root[21]), hold = Pointer(root[18]);
        var visit = Table(port,15);
        var ocean = Table(sea,8);
        var sailing = Table(hold,11);
        Require(visit[0] == 0 && visit[8] == 0 && visit[10] == 0, "仍在港口設施或陸地，無法移動。");
        // 海圖表可共用較早的 vtable，也可在海域資料後緊接一份自己的 vtable。
        int chart=Pointer(root[20]), header=Vtable(chart);
        int boundary=header+Short(header)==chart ? header : chart;
        Require(ocean[0] == sea+4 && ocean[1] == 0 && ocean[2] == sea+8 && ocean[3] == sea+20 &&
            Size(sea) == 52 && sea+52 == boundary && Enumerable.Range(2,7).All(j=>Int(sea+j*4)==0) &&
            Enumerable.Range(4,4).All(j=>ocean[j]==sea+20+4*j),
            "海域記錄與海上樣本不同，無法確認位置來源。");
        int region = Scalar(sea,ocean[0]);
        Require(region is >=1 and <=16, "海域編號無法辨認。");
        void Set(int at,int value)
        {
            if (copy != null) BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(at,4),value);
        }
        if (target != null) Set(ocean[0],target.Sea);

        // ListAutoSailPorts 是三個目的港，與已啟用的航路圖、到訪紀錄分開。
        int stops = Pointer(visit[13]), rewards = Pointer(visit[14]);
        Require(visit[13] == port+Size(port)-8 && visit[14] == port+Size(port)-4 &&
            rewards == port+Size(port) && Int(rewards) == 10 && stops == rewards+44 && Int(stops) == 3 &&
            stops+16 == Pointer(visit[4]) && stops+16 <= Pointer(root[2]), "自動航行目的港位置未核對。");
        bool hasStops = false;
        for (int j=1;j<=3;j++)
        {
            int at = stops+j*4, id = Int(at);
            Require(id == 0 || WorldPorts.Kind(id) != 0, "保留未辨識的自動航行目的地。");
            hasStops |= id!=0;
            Set(at,0);
        }
        Require(sailing[0] == hold+8 && sailing[5] == 0 && sailing[9] == hold+Size(hold)-4 &&
            (sailing[10] == 0 || sailing[10] == hold+7), "自動航行欄位或節點清單尚未核對。");
        int route = Pointer(sailing[9]), nodes = Int(route);
        Require(route == hold+Size(hold) && nodes is >=0 and <=4096 && route+4+nodes*8 <= Pointer(sailing[7])
            && Pointer(sailing[7]) < Pointer(sailing[0]), "自動航行路線範圍異常。");
        int node = OptionalInt(hold,sailing,6) ?? 0;
        Require(node>=0 && node<=nodes && (sailing[6]==0 || sailing[6]==hold+28 &&
            sailing.Where((_,j)=>j!=6).All(at=>at==0 || Math.Abs(at-sailing[6])>=4)), "航線進度欄位異常。");
        bool automatic = Flag(sailing[10]);
        if (copy != null && sailing[10]!=0) copy[sailing[10]]=0;
        if (sailing[6]!=0) Set(sailing[6],0);
        Set(route,0);

        // 座標在每艘 FBBaseShipData；出港樣本全船共用同一個海面出口。ESailMode.DropAnchor = 0。
        var fleet = FleetRows(out _);
        bool anchored = !automatic && !hasStops && nodes==0 && node==0;
        float x=0,z=0;
        foreach (var entry in fleet)
        {
            int row=entry.TypeField-12;
            var fields=Table(row,23);
            Require(fields[5]==row+20 && fields[6]==row+32 && fields[5]+12<=row+Size(row)
                && Enumerable.Range(7,16).All(j=>j==20 || fields[j]==0 || fields[j]>=row+48),
                "船體位置與其他欄位重疊。");
            float Axis(int offset)
            {
                float value = BitConverter.Int32BitsToSingle(Int(fields[5]+offset));
                Require(float.IsFinite(value), "船艦位置數值異常。");
                return value;
            }
            float sx=Axis(0), sy=Axis(4), sz=Axis(8);
            Require(Math.Abs(sx)<=65536 && Math.Abs(sz)<=32768, "位置超出世界海圖。");
            if (entry.Ship.Flagship) (x,z)=(sx,sz);
            if (target!=null)
            {
                Set(fields[5],BitConverter.SingleToInt32Bits(target.X));
                Set(fields[5]+4,0);
                Set(fields[5]+8,BitConverter.SingleToInt32Bits(target.Z));
            }
            anchored &= sy==0;
            for(int j=11;j<=14;j++)
            {
                if(fields[j]==0) continue;
                int at=fields[j];
                Require(at>fields[10] && at+4<=fields[15] && at>=row+48 &&
                    fields.Where((_,k)=>k!=j).All(pos=>pos==0 || Math.Abs(pos-at)>=4),
                    "收帆與航速欄位位置異常。");
                int value=Scalar(row,at);
                Require(j==11 ? value is >=0 and <=2 : float.IsFinite(BitConverter.Int32BitsToSingle(value)),
                    "無法辨識目前航行模式。");
                anchored &= value==0;
                Set(at,0);
            }
        }
        return new(region,x,z,fleet.Length,automatic,nodes,anchored);
    }

    private byte[] AnchorageBytes(int id)
    {
        if (!WorldPorts.Locations.TryGetValue(id,out var place)) throw new InvalidDataException("無對應的海上出口。");
        var copy=(byte[])raw.Clone();
        AnchorageFields(copy,place);
        return copy;
    }

    internal byte[] WithAnchorage(int id)
    {
        var data=AnchorageBytes(id);
        if(raw.AsSpan().SequenceEqual(data)) return original;
        var result=Packed.Deflate(data);
        VerifyAnchorage(result,id);
        return result;
    }

    internal void VerifyAnchorage(byte[] candidate,int id)
    {
        byte[] expected=AnchorageBytes(id);
        var after=new SaveFile(candidate,Slot);
        Require(after.raw.AsSpan().SequenceEqual(expected),"目的地不符或其他進度有所變動。");
        var state=after.ReadAnchorage();
        var target=WorldPorts.Locations[id];
        Require(state.Anchored && state.X==target.X && state.Z==target.Z && state.Sea==target.Sea &&
            after.raw.AsSpan().SequenceEqual(after.AnchorageBytes(id)), "全艦隊位置、下錨或原航線未核對成功。");
    }
}

public partial class BridgeWindow
{
    private void OpenAnchorage(int portId) => Edit(row=>AnchorageEditor(row,portId));

    internal SaveEditor AnchorageEditor(SlotRow row,int portId)
    {
        var file=row.File!;
        if (!WorldPorts.Locations.TryGetValue(portId,out var to))
            throw new InvalidDataException("此地點未核對海上出口，無法移動。");
        string destination=$"{to.Name}  #{to.Id}　·　{WorldPorts.Category(to.Kind)}";
        var box=Stack(LabelText(destination,21,Dark,true),
            Note($"海域 #{to.Sea}　·　海上出口 X {to.X:0.##}，Z {to.Z:0.##}"),
            Note(WorldPorts.Purpose(to.Id)), Note($"地點設施　{WorldPorts.Facilities(to.Id)}"));
        AnchorageState? state=null;
        string? issue=null;
        try { state=file.ReadAnchorage(); }
        catch(InvalidDataException ex) { issue=ex.Message; }
        box.Children.Add(Line(Note(issue ?? $"目前海域 #{state!.Sea}　·　旗艦 X {state.X:0.##}，Z {state.Z:0.##}　·　共 {state.ShipCount} 艘",
            issue==null ? Teal : "#99441E")));
        box.Children.Add(Line(Note("全艦隊移到遊戲設定的海上出口，收帆下錨並取消自動航行。保留原本朝向、探索與停靠紀錄，不進入設施、不領取獎勵。請由遊戲起錨並自行靠岸。")));
        if (to.Id is 267 or 2671)
            box.Children.Add(Line(Note("雷克雅維克的商港與補給港共用海上出口。靠岸後可用的設施由遊戲進度決定。")));
        box.Children.Add(Line(Note("已核對存檔欄位，讀檔後位置與遊戲事件仍待實測。請用獨立手動槽，避開戰鬥、任務過場和強制航行。")));
        SavePlan Prepare()
        {
            if(state==null) throw new InvalidDataException(issue);
            return new($"{destination}　·　全艦隊 {state.ShipCount} 艘\n海域 #{state.Sea} → #{to.Sea}\n" +
                $"旗艦 ({state.X:0.##}, {state.Z:0.##}) → ({to.X:0.##}, {to.Z:0.##})\n" +
                $"自動航行 {(state.Auto ? "開啟" : "關閉")} → 關閉　·　路線節點 {state.Nodes} → 0\n" +
                "海上 → 海上，停在出口下錨。現有日期、上次停靠地、圖鑑及任務進度不變。",
                ()=>file.WithAnchorage(portId), bytes=>file.VerifyAnchorage(bytes,portId),SyncIndex:true);
        }
        return new(this,row,"艦隊移動　·　港外下錨","僅限海上存檔，商港、補給港與登陸點都不會自動進入。",Card(box),Prepare,820,550);
    }
}
