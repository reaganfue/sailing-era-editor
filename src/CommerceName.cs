using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // 本版 466 筆既有商會中最長為 27 個 UTF-8 位元組。這是本工具驗證過的範圍。
    internal const int CommerceNameByteLimit = 27;

    private InvestmentRow CommerceNameTarget(PortInvestment before,string name)
    {
        Require(!string.IsNullOrWhiteSpace(before.Commerce) && before.InvestmentIssue==null,"須選擇已建立且可核對的商會。");
        var rows=InvestmentRows();
        var target=rows.SingleOrDefault(t=>t.Value==before && t.CommerceRow!=0)
            ?? throw new System.IO.InvalidDataException("商港或商會原始資料已變動，請重新核對。");
        if (string.Equals(before.Commerce,name,StringComparison.Ordinal)) return target;
        ValidateNameText(name,"商會名稱",CommerceNameByteLimit);
        var key=name.Normalize(NormalizationForm.FormKC);
        foreach (var entry in rows.Where(t=>t.CommerceRow!=0 && t.Value.Id!=before.Id))
        {
            string? other=entry.Value.Commerce;
            Require(other!=null,"其他商會資料不完整，無法核對名稱。");
            Require(!string.Equals(key,other!.Normalize(NormalizationForm.FormKC),StringComparison.OrdinalIgnoreCase),
                $"名稱與商港 #{entry.Value.Id} 的商會重複。");
        }
        var fields=Table(target.CommerceRow,28,29);
        var buildings=ExplorationIds(fields[18]).ToHashSet();
        Require(ExplorationIds(fields[26]).All(buildings.Contains),"新建築清單與既有商會建築不符。");
        CommerceFleets(target.CommerceRow,before.Id,new());
        return target;
    }

    internal void ValidateCommerceName(PortInvestment before,string name) => CommerceNameTarget(before,name);

    private byte[] BuildCommerceName(PortInvestment before,string name)
    {
        var target=CommerceNameTarget(before,name);
        if (name==before.Commerce) return raw;
        var bytes=Encoding.UTF8.GetBytes(name);
        int address=Pointer(Table(target.CommerceRow,28,29)[1]);
        int size=Int(address);
        if (bytes.Length<=size)
        {
            // 僅覆蓋既有字串及原終止位元組，清除縮短後的舊字尾。
            var copy=(byte[])raw.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(address),bytes.Length);
            bytes.CopyTo(copy,address+4);
            copy.AsSpan(address+4+bytes.Length,size+1-bytes.Length).Clear();
            return copy;
        }
        using var writer=new InventoryWriter(raw);
        AppendCommerce(writer,target,before,bytes);
        return writer.Finish();
    }

    // 比對原表欄位排列、所有純量、向量、商隊與交易歷史。搬移後的子表仍須引用原 vtable。
    private byte[] CommerceNameBody(InvestmentRow entry)
    {
        int row=entry.CommerceRow, table=Vtable(row), name=Pointer(Table(row,28,29)[1]);
        var children=new SortedSet<int>();
        CommerceFleets(row,entry.Value.Id,children);
        var bytes=At(row+4,name-row-4).ToArray();
        foreach (int child in children)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(child-row-4),Vtable(child));
        return At(table,Short(table)).ToArray().Concat(bytes).ToArray();
    }

    internal byte[] WithCommerceName(PortInvestment before,string name)
    {
        var data=BuildCommerceName(before,name);
        if (ReferenceEquals(data,raw)) return original;
        var result=Packed.Deflate(data);
        VerifyCommerceName(result,before,name);
        return result;
    }

    internal void VerifyCommerceName(byte[] candidate,PortInvestment before,string name)
    {
        var expected=BuildCommerceName(before,name);
        if (ReferenceEquals(expected,raw))
        {
            Require(original.AsSpan().SequenceEqual(candidate),"未改商會名稱卻改寫存檔。");
            return;
        }
        var read=new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected),"商會改名含預覽之外的變動。");
        var prior=InvestmentRows();
        var updated=read.InvestmentRows();
        var next=before with { Commerce=name };
        Require(updated.Select(e=>e.Value).SequenceEqual(prior.Select(e=>e.Value==before ? next : e.Value)) &&
            CommerceNameBody(prior.Single(e=>e.Value==before)).SequenceEqual(
                read.CommerceNameBody(updated.Single(e=>e.Value==next))),
            "商會名稱、建築、投資、商隊或其他商港資料與預覽不符。");
    }
}
