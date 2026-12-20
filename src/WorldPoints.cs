using System;
using System.Collections.Generic;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal sealed record AtlasPoint(int Row,float X,float Z,int Column,int Line);

internal sealed partial class WorldAtlas
{
    internal Dictionary<AtlasKey,string> PositionNotes { get; } = new();
    // GameObjectLocation.objectType 與 TreasureMap.type 是兩份列舉。
    // location 的兩個單精度值沿用 ChartArea 的世界海圖軸，保留浮點原值。
    private void LoadPoints(AtlasTables t)
    {
        var seen=new Dictionary<AtlasKey,string>();
        foreach (int r in t.Rows(1786716))
        {
            AtlasKind? kind=t.Number(r,1) switch { 2=>Discovery,3=>Treasure,5=>Wreck,_=>null };
            if (kind==null) continue;
            var key=new AtlasKey(kind.Value,t.Number(r,2));
            int row=t.Number(r,0);
            string label=$"大地圖物件 #{row} → {key}";
            int[] pair=t.Values(r,5);
            bool dynamicLocation=t.Flag(r,3)!=0;
            string evidence=$"#{row} {(dynamicLocation?"動態":"固定")} 原值 ({string.Join("、",pair.Select(BitConverter.Int32BitsToSingle))})";
            bool conflict=seen.TryGetValue(key,out var prior);
            seen[key]=conflict?prior+"／"+evidence:evidence;
            void Reject(string reason)
            {
                Issues.Add(label+reason);
                PositionNotes[key]=reason+"　"+seen[key];
                Points.Remove(key);
            }
            if (conflict) { Reject(" 位置重複或衝突，停用定位"); continue; }
            if (dynamicLocation) { Reject(" 動態位置"); continue; }
            if (!Entries.ContainsKey(key)) { Issues.Add(label+" 缺少目標定義"); continue; }
            if (pair.Length!=2 || t.Number(r,4)!=0 || t.Values(r,6).Any(x=>x!=0))
            { Reject(" 位置不完整或另有偏移"); continue; }
            float x=BitConverter.Int32BitsToSingle(pair[0]),z=BitConverter.Int32BitsToSingle(pair[1]);
            if (!float.IsFinite(x) || !float.IsFinite(z) || x< -65536 || x>=65536 || z<= -32768 || z>32768)
            { Reject(" 超出海圖"); continue; }
            Points.Add(key,new(row,x,z,(int)Math.Floor((x+65536d)/128),(int)Math.Floor((32768d-z)/128)));
        }
    }
}
