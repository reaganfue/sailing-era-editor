using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

internal sealed record GiftChoice(int Id,int Quantity,int Given,bool Gained,string Reason);

internal sealed partial class SaveFile
{
    internal GiftChoice[] ReadGiftChoices(TavernContact contact)
    {
        var person=ReadTavernJournal().SingleOrDefault(t=>t.Person==contact)
            ?? throw new InvalidDataException("酒館、人物或好感資料已變動，請重新選取。");
        var ids=DiscoveryCatalog.Current.Profile(contact.Id)?.Preferences ?? [];
        Require(ids.Length==3 && ids.Distinct().Count()==ids.Length &&
            ids.All(i=>i is >=40001 and <=40038),"無法核對此人的三項偏好。");
        var bag=EquipmentInventory();
        var gained=ReadGainedItems();
        return ids.Select(id=>
        {
            var stock=BagQuantity(bag,id);
            return new GiftChoice(id,stock.Quantity,person.Gifts.Count(g=>g==id),gained.Contains(id),
                stock.Reason!="" ? stock.Reason : stock.Quantity>0 ? "已有，保留原數量" : "");
        }).ToArray();
    }

    private byte[] BuildGifts(TavernContact contact,int[] ids,out int[] gained,out BagEntry[] items)
    {
        var allowed=ReadGiftChoices(contact).Where(g=>g.Reason=="").Select(g=>g.Id).ToArray();
        Require(ids.Length>0 && ids.Length<=allowed.Length && ids.Distinct().Count()==ids.Length &&
            ids.All(allowed.Contains),"請只勾選本人的缺少禮物，每種限補一件。");
        var bag=EquipmentInventory();
        Require(ids.Length<=bag.Capacity-bag.Bag.Length,"背包空位不足，請減少勾選項目。");
        var history=ReadGainedItems();
        gained=history.Union(ids).ToArray();
        Require(gained.Length<=4096,"物品取得紀錄空間不足。");
        long first=NextItemGuid(bag.Bag.Max(b=>b.Guid),ids.Length);
        var added=ids.Select((id,i)=>new BagEntry(id,1,first+i)).ToArray();
        items=[..bag.Bag,..added];
        using var writer=new InventoryWriter(raw);
        int at=writer.Vector(bag.BagField,items.Length);
        foreach (int table in TableVector(bag.BagField,bag.Capacity))
        {
            writer.Point(at,writer.CopyItem(raw,table));
            at+=4;
        }
        foreach (var gift in added)
        {
            writer.Point(at,writer.Item(gift.Id,1,gift.Guid));
            at+=4;
        }
        if (gained.Length!=history.Length) writer.WriteIds(GainedField(),gained);
        return writer.Finish();
    }

    internal byte[] WithGifts(TavernContact contact,int[] ids)
    {
        var candidate=Packed.Deflate(BuildGifts(contact,ids,out _,out _));
        VerifyGifts(candidate,contact,ids);
        return candidate;
    }

    internal void VerifyGifts(byte[] candidate,TavernContact contact,int[] ids)
    {
        var expected=BuildGifts(contact,ids,out var gained,out var items);
        var read=new SaveFile(candidate,Slot);
        var before=EquipmentInventory();
        var after=read.EquipmentInventory();
        Require(read.raw.AsSpan().SequenceEqual(expected) && read.ReadGainedItems().SequenceEqual(gained) &&
            before.Capacity==after.Capacity && before.Items.SequenceEqual(after.Items) && after.Bag.SequenceEqual(items),
            "禮物、物品取得紀錄、背包或其他資料與預覽不符。");
    }
}

public partial class BridgeWindow
{
    private SaveEditor GiftEditor(SlotRow row,TavernContact person)
    {
        var file=row.File!;
        var gifts=file.ReadGiftChoices(person);
        var boxes=new Dictionary<GiftChoice,CheckBox>();
        string title=$"{SocialName(person.Id)} #{person.Id}　·　{PubTitle(person.Port)}";
        const string scope="只加入船員背包，首次持有時同步物品取得紀錄。保留好感、贈禮、線索和人物獎勵，讀檔後仍須親自送禮。";
        var choices=Stack(LabelText(title,16,Dark,true));
        string Label(GiftChoice gift)=>Items.Single(i=>i.Category=="一般物品" && i.Id==gift.Id).Name+$" #{gift.Id}";
        string Change(GiftChoice gift)=>$"{Label(gift)}　0 → 1　·　"+(gift.Gained ? "已有取得紀錄" : "新增取得紀錄");
        foreach (var gift in gifts)
        {
            string given=$"　·　曾贈送 {gift.Given} 次";
            if (gift.Reason!="")
            {
                choices.Children.Add(Line(Note($"{Label(gift)}　背包 {gift.Quantity} 件{given}　·　{gift.Reason}")));
                continue;
            }
            var box=new CheckBox { Content=Change(gift)+given,Margin=new Thickness(0,12,0,8) };
            AutomationProperties.SetName(box,$"禮物 {gift.Id}");
            boxes.Add(gift,box);
            choices.Children.Add(box);
        }
        if (boxes.Count==0) choices.Children.Add(Line(Note("目前沒有可補入的偏好禮物。",Teal)));
        choices.Children.Add(Line(Note(scope,Teal)));
        SavePlan Prepare()
        {
            var selected=boxes.Where(p=>p.Value.IsChecked==true).Select(p=>p.Key).ToArray();
            if (selected.Length==0) throw new InvalidDataException("請先勾選至少一件缺少的禮物。");
            int[] ids=selected.Select(g=>g.Id).ToArray();
            string summary=$"{title}\n{string.Join("\n",selected.Select(Change))}\n新增 {ids.Length} 件，佔用 {ids.Length} 格背包。\n\n{scope}";
            return new(summary,()=>file.WithGifts(person,ids),bytes=>file.VerifyGifts(bytes,person,ids));
        }
        return new(this,row,"準備送禮","每種缺少的偏好禮物可補一件。已持有的禮物保留原數量。",Card(choices),Prepare,810,510);
    }
}
