using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed class LandTreasureProgress(Dictionary<int,HashSet<int>> finishedByMap)
{
    internal bool? Finished(int map,int gameEvent) =>
        finishedByMap.TryGetValue(map,out var finished)?finished.Contains(gameEvent):null;
}

internal sealed partial class SaveFile
{
    internal LandTreasureProgress ReadLandTreasureProgress()
    {
        // FBLandExploreDB.AllLandMaps → FBExploreMapData.MapId／FinshedEvents。
        // 只表示事件有完成紀錄。事件種類不包含獎勵分支、本次實例或重置時間。
        var root=Table(Pointer(12),54);
        int end=Pointer(root[33]);
        int land=Pointer(root[34],end);
        int mapsField=Table(land,1,2)[0];
        int maps=Pointer(mapsField,end);
        Require(maps>=land+Size(land) && Int(maps)<=(end-maps-4)/4,"陸地地圖名單超出存檔區段。");
        var records=new Dictionary<int,HashSet<int>>();
        foreach (int row in TableVector(mapsField,4096))
        {
            Require(row<end,"陸地地圖超出存檔區段。");
            var fields=Table(row,7,8);
            int rowEnd=row+Size(row);
            Require(rowEnd<=end,"陸地地圖超出存檔區段。");
            int mapId=Scalar(row,fields[0]);
            var finished=new HashSet<int>();
            if (fields[1]!=0)
            {
                int events=Pointer(fields[1],end);
                int count=Int(events);
                Require(events>=rowEnd && count is >=0 and <=4096 && count<=(end-events-4)/4,
                    "陸地完成事件名單超出存檔區段。");
                for (int i=0;i<count;i++)
                {
                    int gameEvent=Int(events+4+4*i);
                    Require(gameEvent>0,"陸地完成事件編號無效。");
                    finished.Add(gameEvent);
                }
            }
            Require(mapId>0 && records.TryAdd(mapId,finished),"陸地地圖編號無效或重複。");
        }
        return new(records);
    }
}

internal sealed partial class WorldCatalog
{
    internal IEnumerable<TreasureSource> ReadLandTreasureEvents(WorldAtlas atlas)
    {
        LandTreasureProgress? progress=null;
        if (Frame==null && QuestSave!=null)
        {
            try { progress=QuestSave.ReadLandTreasureProgress(); }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            {
                string reason=ex is InvalidDataException?ex.Message:"陸地完成事件資料超出可讀範圍。";
                return atlas.ReadLandTreasureEvents(null).Select(source=>source with
                {
                    Detail=source.Detail+"\n陸地完成事件紀錄拒讀　"+reason
                });
            }
        }
        return atlas.ReadLandTreasureEvents(progress==null?null:progress.Finished);
    }
}
