using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal static class CommerceNameChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("商會改名驗收失敗，"+reason);
    }

    private static void Reject(Action test,string reason)
    {
        try { test(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("商會改名未攔截，"+reason);
    }

    // 獨立由商會向量核對被選中的元素、名稱及子表原始 vtable 位置。
    private sealed class Layout(byte[] data)
    {
        internal int Value(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        private int Follow(int p)=>p+Value(p);
        private int Field(int t,int n)=>t+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(t-Value(t)+4+2*n));
        private int[] ArrayOf(int t,int n)
        {
            int p=Follow(Field(t,n));
            return Enumerable.Range(0,Value(p)).Select(j=>p+4+4*j).ToArray();
        }
        internal (int Reference,int Row,int Name) Find(int id)
        {
            int field=ArrayOf(Follow(Field(Follow(12),36)),0).Single(p=>Value(Field(Follow(p),0))==id);
            int row=Follow(field);
            return (field,row,Follow(Field(row,1)));
        }
        internal int Origin(int port)
        {
            int fleet=Follow(ArrayOf(Find(port).Row,27).First());
            return Field(Follow(Field(fleet,2)),0);
        }
        internal int Building(int port)=>ArrayOf(Find(port).Row,18).First();
        internal byte[] Body(int id)
        {
            var (_,row,name)=Find(id);
            var region=data[(row+4)..name];
            void Table(int x)=>BinaryPrimitives.WriteInt32LittleEndian(region.AsSpan(x-row-4),x-Value(x));
            foreach (var fleet in ArrayOf(row,27).Select(Follow))
            {
                Table(fleet);
                int lane=Follow(Field(fleet,2));
                Table(lane);
                foreach (int item in ArrayOf(lane,5).Select(Follow)) Table(item);
                foreach (int trade in ArrayOf(fleet,3).Select(Follow))
                {
                    Table(trade);
                    for (int j=3;j<=5;j++)
                        foreach (int item in ArrayOf(trade,j).Select(Follow)) Table(item);
                }
            }
            int v= row-Value(row);
            return data.AsSpan(v,BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(v))).ToArray().Concat(region).ToArray();
        }
    }

    internal static void Run(string root)
    {
        byte[] Load(int slot,bool old=false)=>File.ReadAllBytes(Path.Combine(root,"PlayerData",slot+(old ? ".old":"")));
        static byte[] Raw(byte[] bytes)=>Packed.Inflate(bytes,32<<20);
        static PortInvestment Account(SaveFile file,int port)=>file.ReadPortInvestments().Single(a=>a.Id==port);
        int names=0,neighbors=0;
        for (int j=0;j<15;j++)
        {
            var bytes=Load(j/2,j%2==1);
            var save=new SaveFile(bytes,j/2);
            var data=Raw(bytes);
            var layout=new Layout(data);
            foreach (var port in save.ReadPortInvestments().Where(p=>p.Commerce!=null))
            {
                int at=layout.Find(port.Id).Name, size=layout.Value(at);
                Check(size is >=9 and <=27 && Encoding.UTF8.GetString(data,at+4,size)==port.Commerce &&
                    data[at+4+size]==0,"名稱指標或原字串範圍");
                if (size%4==0 && data[at+6+size]==62) neighbors++;
                names++;
            }
        }
        Check(names==466 && neighbors==9,"既有商會及相鄰 vtable 樣本數");

        byte[] Rename(byte[] source,int slot,int port,string name)
        {
            var save=new SaveFile(source,slot);
            var selected=Account(save,port);
            var renamed=save.WithCommerceName(selected,name);
            var read=new SaveFile(renamed,slot);
            Check(Account(read,port)==(selected with { Commerce=name }) && read.Coins==save.Coins &&
                read.ReadPortInvestments().Where(t=>t.Id!=port).SequenceEqual(save.ReadPortInvestments().Where(t=>t.Id!=port)),
                "商會、他港或資金改動");
            var expected=Raw(source);
            var result=Raw(renamed);
            var from=new Layout(expected);
            var to=new Layout(result);
            var (reference,_,address)=from.Find(port);
            Check(from.Body(port).SequenceEqual(to.Body(port)),"商隊、建築、投資、歷史交易或共用 vtable 指向改變");
            int prior=from.Value(address);
            var bytes=Encoding.UTF8.GetBytes(name);
            if (bytes.Length<=prior)
            {
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(address),bytes.Length);
                expected.AsSpan(address+4,prior+1).Clear();
                bytes.CopyTo(expected,address+4);
                Check(expected.SequenceEqual(result),"覆蓋原名稱之外的資料或未清除舊名稱尾端");
            }
            else
            {
                Check(to.Find(port).Row>=expected.Length && result.Length>expected.Length,"加長未隔離新的商會資料");
                result.AsSpan(8,4).CopyTo(expected.AsSpan(8));
                result.AsSpan(reference,4).CopyTo(expected.AsSpan(reference));
                Check(result.AsSpan(0,expected.Length).SequenceEqual(expected),"加長時改到其他向量或原表");
            }
            return renamed;
        }

        var original=Load(4);
        var file=new SaveFile(original,4);
        var london=Account(file,101);
        Check(ReferenceEquals(original,file.WithCommerceName(london,london.Commerce!)),"保留原值仍重壓");
        var absent=new SaveFile(Load(0),0);
        Reject(()=>absent.WithCommerceName(Account(absent,101),"北海"),"未建立商會");
        Reject(()=>file.WithCommerceName(london with {Id=2671},"北海"),"補給港");
        Reject(()=>file.WithCommerceName(london with {Id=104},"北海"),"商會歸屬錯誤");
        foreach (string invalid in new[] {"","　"," 前","後 ","甲\0乙","甲\n乙","甲\u202e乙","甲\ud800","\u0301",
            new string('港',10),Account(file,104).Commerce!})
            Reject(()=>file.WithCommerceName(london,invalid),"空白、特殊字元、過長或同名");
        var renamed=Rename(original,4,101,"北海商會");
        var changed=new SaveFile(renamed,4);
        Reject(()=>changed.WithCommerceName(london,"南海"),"過期名稱");
        Reject(()=>file.VerifyCommerceName(changed.WithCoins(100),london,"北海商會"),"夾帶金幣變更");
        var mixed=Rename(original,4,104,"Sea & 港·A");
        var ascii=new SaveFile(mixed,4);
        Reject(()=>ascii.WithCommerceName(Account(ascii,101),"ＳＥＡ & 港·Ａ"),"全半形或大小寫重名");
        Rename(Load(3),3,212,"新杭商社");
        Rename(Load(5),5,213,"海洋之星商會");
        Rename(Load(5),5,221,"A");
        var shorter=Rename(Load(7),7,212,"東港");
        Rename(shorter,7,212,"東海商會遠洋航行社");
        Rename(Load(7),7,247,"南十字星商會");
        foreach (bool firstName in new[] {true,false})
        {
            var bytes=firstName ? Rename(original,4,183,"東印度遠洋貿易商會") : original;
            var current=new SaveFile(bytes,4);
            var account=Account(current,183);
            var funded=current.WithPortInvestment(account,account with { Technology=999 });
            var final=firstName ? funded : Rename(funded,4,183,"東印度遠洋貿易商會");
            var finalSave=new SaveFile(final,4);
            Check(Account(finalSave,183)==(Account(file,183) with { Commerce="東印度遠洋貿易商會",Technology=999 }),
                "首次補建投資及加長改名互相覆蓋");
        }
        foreach (int invalid in new[] { -1,0,1 })
        {
            var corrupt=Raw(original);
            var position=new Layout(corrupt).Find(101).Name;
            int count=BinaryPrimitives.ReadInt32LittleEndian(corrupt.AsSpan(position));
            if (invalid<0) BinaryPrimitives.WriteInt32LittleEndian(corrupt.AsSpan(position),int.MaxValue);
            else corrupt[position+4+(invalid==0 ? 0 : count)]=255;
            Reject(()=>new SaveFile(Packed.Deflate(corrupt),4).WithCommerceName(london,"北海"),"長度、UTF-8 或終止符異常");
        }
        foreach (bool wrongPort in new[] {true,false})
        {
            var corrupt=Raw(original);
            var layout=new Layout(corrupt);
            int field=wrongPort ? layout.Origin(101) : layout.Building(101);
            Check(layout.Value(field)==101,"商會商隊或建築損壞測試位置");
            BinaryPrimitives.WriteInt32LittleEndian(corrupt.AsSpan(field),104);
            var invalid=new SaveFile(Packed.Deflate(corrupt),4);
            Reject(()=>invalid.ValidateCommerceName(london,"北海"),"異港商隊或重複建築");
            Reject(()=>invalid.WithCommerceName(london,"北海遠洋商會"),"未核對的商會子表搬移");
        }
        Console.WriteLine("通過 15 檔 466 商會名稱、9 筆相鄰索引樣本、原位縮短、加長、重名、商隊與投資順序保護。");
    }
}
