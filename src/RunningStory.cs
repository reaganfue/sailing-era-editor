using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SailingEra;

internal sealed partial class RunningGame
{
    // 來源身分沿用 Detect 的玩家、艦隊與場景。中間漏讀一批也要產生新的攻略序號。
    internal sealed class StoryBatches
    {
        private (Guid Session,nint Tasks,int? Slot) origin;
        private Guid id;
        private long sequence;

        internal StoryFrame? Reset()
        {
            origin=default;
            return null;
        }

        internal StoryFrame? Accept(StoryQuery query,nint tasks,StoryFrame a,StoryFrame b)
        {
            if (tasks==0 || !StoryWire.ValidFrame(a,query) || !StoryWire.ValidFrame(b,query)) return Reset();
            byte[] bytes=StoryWire.Encode(a);
            if (bytes.Length>StoryWire.ReplyLimit || !bytes.AsSpan().SequenceEqual(StoryWire.Encode(b))) return Reset();
            var key=(a.SessionId,tasks,a.Slot);
            if (origin!=key)
            {
                origin=key;
                id=Guid.NewGuid();
                sequence=0;
            }
            return b with {SessionId=id,Sequence=++sequence};
        }
    }

    private readonly StoryBatches batches=new();

    internal static T[]? ReadOptional<T>(Func<T[]?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { return null; }
    }

    internal string StoryStatus {get;private set;}="等待原版當局";

    internal StoryFrame? ReadStory(StoryQuery query,CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var before=Detect(true);
            token.ThrowIfCancellationRequested();
            StoryStatus=before.Session==Guid.Empty
                ? (before.Id==0?"已斷線　":"等待原版當局　")+before.Title+"　"+before.Detail
                : before.Battle || before.Land!=null?"等待原版當局　請在港內或海上且未交戰時使用。":"切場中或讀值尚未穩定";
            if (before.Session==Guid.Empty || before.Battle || before.Land!=null ||
                current is not { } first || checkedBuild is not { } build) return batches.Reset();
            using var handle=OpenProcess(0x0010,false,before.Id);
            if (handle.IsInvalid) return batches.Reset();
            try
            {
                var read=new JournalReader(handle,build.Base,first.Visit,first.Data,before.Session,token);
                var a=read.Take(query);
                var b=read.Take(query);
                token.ThrowIfCancellationRequested();
                var after=Detect(true);
                token.ThrowIfCancellationRequested();
                if (before.Session!=after.Session || after.Battle || before.Data?.Date!=after.Data?.Date ||
                    a.Tasks!=b.Tasks || !a.Lists.SequenceEqual(b.Lists)) return batches.Reset();
                return batches.Accept(query,a.Tasks,a.Frame,b.Frame);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            {
                return batches.Reset();
            }
        }
    }

    // 只在核對過原版 Build 的當局讀取已知欄位。List 版本外再比較兩批內容，捕捉物件原地更新。
    private sealed class JournalReader(SafeProcessHandle game,nint image,Visit visit,Overview data,Guid session,CancellationToken token)
    {
        private readonly List<(nint List,nint Array,int Version)> lists=new();
        private int budget;
        private long Read(nint address,nuint size=8)
        {
            token.ThrowIfCancellationRequested();
            if (--budget<0 || address<0x10000 || !ReadProcessMemory(game,address,out long value,size,out var count) || count!=size)
                throw new InvalidDataException();
            return value;
        }
        private int Int(nint p)=>(int)Read(p,4);
        private bool Flag(nint p)=>(byte)Read(p,1) switch {0=>false,1=>true,_=>throw new InvalidDataException()};
        private nint Ref(nint p)
        {
            long value=Read(p);
            if (value<0x10000 || (value&7)!=0) throw new InvalidDataException();
            return (nint)value;
        }
        private T[] Rows<T>(nint list,int max,Func<nint,T> parse,bool ids=false)
        {
            int version=Int(list+0x1c), count=Int(list+0x18);
            nint array=Ref(list+0x10);
            if (count<0 || count>max || count>Read(array+0x18)) throw new InvalidDataException();
            var rows=new T[count];
            for (int i=0;i<count;i++)
                rows[i]=parse(ids?array+0x20+4*i:Ref(array+0x20+8*i));
            if (Int(list+0x1c)!=version || Int(list+0x18)!=count || Ref(list+0x10)!=array) throw new InvalidDataException();
            lists.Add((list,array,version));
            return rows;
        }
        private StoryObjective[]? Goals(nint field)=>Read(field)==0?null:Rows(Ref(field),512,
            p=>new StoryObjective(Int(p+0x10),Int(p+0x14),Int(p+0x1c),Flag(p+0x18),Flag(p+0x19)));
        private StoryMission Mission(nint p)
        {
            int group=Int(p+0x14), days=Int(p+0x18);
            return new(Int(p+0x10),group>0?group:null,days>=0?days:null,ReadOptional(()=>Goals(p+0x20)),ReadOptional(()=>Goals(p+0x28)));
        }
        private StoryStock[] Stock(nint bag,int[] ids)
        {
            if (ids.Length==0) return [];
            var counts=ids.ToDictionary(id=>id,_=>0);
            foreach (var row in Rows(Ref(bag+0x20),8192,p=>(Id:Int(p+0x18),Count:Int(p+0x1c))))
            {
                if (row.Count<0 || row.Id<=0) throw new InvalidDataException();
                if (counts.TryGetValue(row.Id,out int n)) counts[row.Id]=checked(n+row.Count);
            }
            return ids.Select(id=>new StoryStock(id,counts[id])).ToArray();
        }

        // FindClue 查持有樹，FindCompletedClue 另查完成集合。兩個來源都完整才回答。
        private StoryClue[] Clues(nint player,int[] ids)
        {
            if (ids.Length==0) return [];
            nint db=Ref(player+0x98);
            nint tree=Ref(Ref(db+0x20)+0x20);
            int count=Int(tree+0x20), version=Int(tree+0x24);
            if (count is <0 or >4096) throw new InvalidDataException();
            var held=new HashSet<int>();
            var pending=new Stack<nint>();
            void Push(nint field)
            {
                if (Read(field)!=0) pending.Push(Ref(field));
            }
            Push(tree+0x10);
            while (pending.TryPop(out nint node))
            {
                int key=Int(node+0x10);
                if (key<=0 || !held.Add(key) || held.Count>count || Int(Ref(node+0x18)+0x10)!=key)
                    throw new InvalidDataException();
                Push(node+0x20);
                Push(node+0x28);
            }
            if (held.Count!=count || Int(tree+0x24)!=version) throw new InvalidDataException();
            lists.Add((tree,0,version));

            nint complete=Ref(db+0x30);
            int stamp=Int(complete+0x38), used=Int(complete+0x24);
            var done=new HashSet<int>();
            if (used is <0 or >8192) throw new InvalidDataException();
            nint slots=used==0?0:Ref(complete+0x18);
            if (used>0 && used>Read(slots+0x18)) throw new InvalidDataException();
            for (int i=0;i<used;i++)
            {
                nint row=slots+0x20+i*12;
                if (Int(row)<0) continue;
                int key=Int(row+8);
                if (key<=0 || !done.Add(key)) throw new InvalidDataException();
            }
            if (done.Count!=Int(complete+0x20) || Int(complete+0x38)!=stamp) throw new InvalidDataException();
            lists.Add((complete,slots,stamp));
            return ids.Select(id=>new StoryClue(id,held.Contains(id),done.Contains(id)?id:0)).ToArray();
        }

        internal (nint Tasks,StoryFrame Frame,(nint,nint,int)[] Lists) Take(StoryQuery query)
        {
            lists.Clear();
            budget=150000;
            nint manager=Ref(Ref(Ref(image+0x3056650)+0xb8)+8);
            nint player=Ref(manager+0x18);
            if (player!=visit.Player || Read(player+0x10)!=visit.Save) throw new InvalidDataException();
            int slot=Int(manager+0x20);
            nint tasks=Ref(player+0x38);
            int trace=Int(tasks+0x20);
            var doing=Rows(Ref(tasks+0x30),4096,Mission);
            var done=Rows(Ref(tasks+0x28),4096,p=>Int(p+0x10));
            var items=ReadOptional(()=>Stock(Ref(Ref(player+0x30)+0x28),query.Items))??[];
            var cargo=ReadOptional(()=>Stock(visit.Hold,query.Items));
            var wanted=query.Roles.ToHashSet();
            // 未找到的角色可能仍在別的容器，不能宣稱未持有。
            StoryRole[] roles=wanted.Count==0?[]:ReadOptional(()=>Rows(Ref(Ref(player+0x58)+0x28),4096,
                p=>new StoryRole(Int(p+0x1c),true,Int(p+0x20),Flag(p+0x18))).Where(r=>wanted.Contains(r.Id)).ToArray())??[];
            int[]? Discovered(int offset)
            {
                if (Read(player+offset)==0) return null;
                nint db=Ref(player+offset);
                return Read(db+0x20)==0?null:Rows(Ref(db+0x20),4096,Int,true);
            }
            var frame=new StoryFrame(Game.Supported,session,1,data.Hero,Int(visit.Scene+0x20),
                slot is >=0 and <=7?slot:null,data.Port,data.Date,Int(Ref(player+0xa8)+0x2c),trace<0?null:trace,
                doing,done,items,roles,ReadOptional(()=>Clues(player,query.Clues))??[],cargo,
                ReadOptional(()=>Discovered(0x100)),ReadOptional(()=>Discovered(0x110)));
            return (tasks,frame,lists.ToArray());
        }
    }
}
