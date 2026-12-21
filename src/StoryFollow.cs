using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

// 顯示選取與遊戲追蹤分開。發出讀取時記住 Generation，失效後回覆不得復活。
internal sealed class StoryFollow
{
    internal long Generation {get;private set;}
    internal WorldCatalog? Catalog {get;private set;}
    internal bool Following {get;private set;}=true;
    internal StoryWalk? Walk {get;private set;}
    internal int Changes {get;private set;}
    internal HashSet<int>? StockChanges {get;private set;}
    internal StoryFrame? Latest {get;private set;}
    private byte[] previous=[];
    private readonly HashSet<Guid> retired=new();

    internal void Stop()
    {
        Generation++;
        if (Catalog?.Frame is { } f) retired.Add(f.SessionId);
        StockChanges=null;
        Latest=null;
        Catalog=null;
        previous=[];
        Walk=null;
        Following=true;
    }
    internal void Pin(StoryWalk? walk)
    {
        if (Catalog==null) return;
        Walk=walk;
        Following=false;
    }
    internal void Track()
    {
        if (!Following) Walk=null;
        Following=true;
        var tracked=Catalog?.Frame?.TracingTask;
        var root=Catalog?.Proofs.Keys.FirstOrDefault(k=>k.IsTask && k.Id==tracked);
        if (root is not {Id:>0} n) {Walk=null;return;}
        if (Walk?.Root!=n) Walk=new(n);
    }

    // 來源選取在查詢途中改變。只消耗同一局的序號，不把過期的內容交給攻略。
    internal bool Skip(StoryFrame frame,long generation)
    {
        if (generation!=Generation || Latest is not { } old || frame.SessionId!=old.SessionId ||
            frame.Sequence!=old.Sequence+1 || frame.Scene!=old.Scene || frame.Slot!=old.Slot ||
            frame.Hero!=old.Hero || frame.Port!=old.Port) return false;
        Latest=old with {Sequence=frame.Sequence};
        return true;
    }

    internal bool Accept(StoryFrame frame,long generation)
    {
        if (generation!=Generation || retired.Contains(frame.SessionId)) return false;
        var old=Latest;
        bool start=frame.SessionId!=old?.SessionId;
        if (start?frame.Sequence!=1:frame.Sequence!=old!.Sequence+1 || frame.Scene!=old.Scene ||
            frame.Slot!=old.Slot || frame.Hero!=old.Hero || frame.Port!=old.Port) return false;
        Latest=frame;
        if (start && old!=null)
        {
            retired.Add(old.SessionId);
            Walk=null;
            Following=true;
        }
        var data=StoryWire.Encode(frame with {Sequence=0});
        if (previous.AsSpan().SequenceEqual(data)) return false;
        StockChanges=null;
        if (old!=null && !start && previous.AsSpan().SequenceEqual(
            StoryWire.Encode(frame with {Sequence=0,Items=old.Items,Cargo=old.Cargo})))
        {
            static IEnumerable<int> Changed(StoryStock[] a,StoryStock[] b)
            {
                var before=a.ToDictionary(i=>i.Id,i=>i.Count);
                var after=b.ToDictionary(i=>i.Id,i=>i.Count);
                return before.Keys.Union(after.Keys).Where(i=>before.GetValueOrDefault(i,-1)!=after.GetValueOrDefault(i,-1));
            }
            StockChanges=Changed(old.Items,frame.Items).Union(Changed(old.Cargo??[],frame.Cargo??[])).ToHashSet();
        }
        Catalog=new(frame,StockChanges!=null?Catalog:null);
        previous=data;
        Changes++;
        if (Following) Track();
        // 當局完成名單僅保留編號。只有原本進行中的實例退出並進入完成名單才交接。
        else if (Walk is { } pinned && pinned.Root.Kind is "任務" or "當局任務" &&
            old?.Doing?.Any(t=>t.Id==pinned.Root.Id)==true && frame.Doing?.All(t=>t.Id!=pinned.Root.Id)==true &&
            frame.Done?.Contains(pinned.Root.Id)==true)
            Walk=new(new("當局完成",pinned.Root.Id));
        return true;
    }
}
