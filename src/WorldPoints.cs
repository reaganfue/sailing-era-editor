using System;
using System.Collections.Generic;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal sealed record AtlasPoint(int Row,float X,float Z,int Column,int Line);

internal sealed partial class WorldAtlas
{
    // GameObjectLocation.objectType 與 TreasureMap.type 是兩份列舉。
    // location 的兩個單精度值沿用 ChartArea 的世界海圖軸，保留浮點原值。
    private void LoadPoints(AtlasTables t)
    {
        var seen=new HashSet<AtlasKey>();
        foreach (int r in t.Rows(1786716))
        {
            AtlasKind? kind=t.Number(r,1) switch { 2=>發現物,3=>寶物,5=>沉船,_=>null };
            if (kind==null) continue;
            var key=new AtlasKey(kind.Value,t.Number(r,2));
            int row=t.Number(r,0);
            string label=$"大地圖物件 #{row} → {key}";
            if (t.Flag(r,3)!=0) { Issues.Add(label+" 動態位置"); continue; }
            if (!Entries.ContainsKey(key)) { Issues.Add(label+" 缺少目標定義"); continue; }
            if (!seen.Add(key)) { Points.Remove(key); Issues.Add(label+" 位置重複，停用定位"); continue; }
            int[] pair=t.Values(r,5);
            if (pair.Length!=2 || t.Number(r,4)!=0 || t.Values(r,6).Any(x=>x!=0))
            { Issues.Add(label+" 位置不完整或另有偏移"); continue; }
            float x=BitConverter.Int32BitsToSingle(pair[0]),z=BitConverter.Int32BitsToSingle(pair[1]);
            if (!float.IsFinite(x) || !float.IsFinite(z) || x< -65536 || x>=65536 || z<= -32768 || z>32768)
            { Issues.Add(label+" 超出海圖"); continue; }
            Points.Add(key,new(row,x,z,(int)Math.Floor((x+65536d)/128),(int)Math.Floor((32768d-z)/128)));
        }
    }
}
