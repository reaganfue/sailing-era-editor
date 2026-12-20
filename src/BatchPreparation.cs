using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private sealed record StockChoice(Item Item)
    {
        public override string ToString() => $"{Item.Category}　{Item.Name}　#{Item.Id}";
    }
    private sealed record StockRequest(int Row,Item Item,int Target);

    // 每一列只讀取前一步核對過的快照。所有候選通過後，才由總表一次加入草稿。
    private static List<DraftItem> PrepareBatch(SlotSnapshot baseline,SlotSnapshot current,
        IEnumerable<StockRequest> selectedRows,out string note)
    {
        var initial=new SaveFile(baseline.Data,baseline.Slot);
        var start=new SaveFile(current.Data,current.Slot);
        var details=new List<string>();
        var unique=new Dictionary<int,StockRequest>();
        foreach (var request in selectedRows)
        {
            int id=request.Item.Id;
            if (unique.TryGetValue(id,out var prior))
            {
                if (prior.Target!=request.Target)
                    throw new InvalidDataException($"第 {prior.Row}、{request.Row} 列　{request.Item.Name} 目標件數衝突。");
                details.Add($"第 {request.Row} 列共用第 {prior.Row} 列。");
            }
            else unique.Add(id,request);
        }

        var steps=new List<DraftItem>();
        foreach (var r in unique.Values.OrderBy(r=>r.Target>start.ReadInventoryStock(r.Item.Id).Quantity))
        {
            int id=r.Item.Id;
            var file=new SaveFile(current.Data,current.Slot);
            var stock=file.ReadInventoryStock(id);
            var label=$"第 {r.Row} 列　{r.Item.Name} #{id}";
            if (stock.Quantity==r.Target) { details.Add(label+" 件數相同，略過。"); continue; }
            if (initial.ReadInventoryStock(id).Quantity!=stock.Quantity)
                throw new InvalidDataException(label+" 與既有草稿件數衝突。請先撤回至該項。");
            try
            {
                stock.Validate(r.Target);
                var data=file.WithInventoryStock(id,r.Target);
                current=current.Stage(data,current.History);
                var next=new SlotRow(current).File!;
                string owner=r.Item.Category=="貨物" ? "艦隊貨艙" : "船員背包";
                string history=file.ReadGainedItems().Contains(id)==next.ReadGainedItems().Contains(id) ? "保留" : "新增";
                string summary=$"{owner}　{label}　{stock.Quantity} → {r.Target} 件　取得紀錄{history}";
                details.Add($"{steps.Count+1}. {summary}");
                steps.Add(new(current,summary,true));
            }
            catch (InvalidDataException ex) { throw new InvalidDataException(label+"　"+ex.Message,ex); }
        }
        note=$"淨變更 {steps.Count} 項　先減少再增加，依序重算容量\n"+string.Join("\n",details);
        return steps;
    }

    private SaveEditor BatchEditor(SlotRow row)
    {
        var current=draft[^1].Snapshot;
        var baseline=draftBase!;
        var diff=WorldDiff.Compare(new SaveFile(baseline.Data,baseline.Slot),row.File!,SocialName);
        var summary=DraftSummary();
        var pending=new List<(Item Item,int Target,CheckBox Include)>();
        var box=Stack();
        var rows=Stack();
        var result=Note("",Dark);
        List<DraftItem>? preview=null;
        SaveEditor editor=null!;
        void CheckSource()
        {
            if (draftBase!=baseline || draft.Count==0 || !ReferenceEquals(current,draft[^1].Snapshot))
                throw new InvalidDataException("草稿已變動，請重新開啟總表。");
        }
        SavePlan Prepare()
        {
            CheckSource();
            if (pending.Count>0) throw new InvalidDataException("請先核對並確認加入草稿，或移除全部候選。");
            return new(summary,()=>current.Data,bytes=>
            {
                if (!bytes.AsSpan().SequenceEqual(current.Data)) throw new InvalidDataException("草稿內容已變動。");
            });
        }
        var accept=ActionButton("確認加入草稿",()=>
        {
            if (preview is not { Count: >0 } verified) return;
            try
            {
                editor.StageBatch(()=>
                {
                    CheckSource();
                    draft.AddRange(verified);
                    redo.Clear();
                });
            }
            catch (Exception ex) { result.Text=ex.Message; }
        });
        void Invalidate()
        {
            preview=null;
            result.Text="";
            accept.IsEnabled=false;
        }
        void Render()
        {
            Invalidate();
            foreach (Grid old in rows.Children) old.Children.Clear();
            rows.Children.Clear();
            for (int i=0;i<pending.Count;i++)
            {
                var index=i;
                rows.Children.Add(Split(pending[i].Include,ActionButton($"移除第 {i+1} 列",()=>
                {
                    pending.RemoveAt(index);
                    Render();
                }),70));
            }
        }
        void Verify()
        {
            Invalidate();
            try
            {
                var requests=pending.Select((p,i)=>(p,i)).Where(x=>x.p.Include.IsChecked==true)
                    .Select(x=>new StockRequest(x.i+1,x.p.Item,x.p.Target));
                preview=PrepareBatch(baseline,current,requests,out var note);
                result.Text=note;
                accept.IsEnabled=preview.Count>0;
            }
            catch (Exception ex) { result.Text=ex.Message; }
        }
        void Open()
        {
            if (box.Children.Count!=0) return;
            var menu=Menu("批次物品",Items.Where(i=>i.Category is "一般物品" or "船材" or "貨物")
                .Where(i=>!SaveFile.HiddenCargo(i.Id) && i.Id is <42001 or >42006).Select(i=>new StockChoice(i)).ToArray());
            var input=NumberInput("批次目標件數",0);
            var info=Note("");
            menu.SelectionChanged+=(_,_) =>
            {
                try
                {
                    var stock=row.File!.ReadInventoryStock(((StockChoice)menu.SelectedItem).Item.Id);
                    info.Text=$"現有 {stock.Quantity} 件　可設 {stock.Minimum} 至 {stock.Maximum} 件　{stock.Reason}";
                    input.Text=stock.Quantity.ToString();
                }
                catch (Exception ex) { info.Text=ex.Message; }
            };
            var add=ActionButton("加入候選",()=>
            {
                Invalidate();
                if (menu.SelectedItem is not StockChoice choice || !TryReadNumber(input,out int target) || target<0)
                { result.Text="請選擇物品並輸入非負整數。"; return; }
                var check=new CheckBox { Content=$"{choice}　目標 {target} 件", IsChecked=true, VerticalAlignment=VerticalAlignment.Center };
                check.Checked+=(_,_)=>Invalidate();
                check.Unchecked+=(_,_)=>Invalidate();
                pending.Add((choice.Item,target,check));
                Render();
            });
            Invalidate();
            box.Children.Add(Card(Stack(Note("選取物品與最終件數　·　只加入勾選列，加入後會清除重做紀錄。",Dark),
                Split(menu,Split(input,add),58),info,rows,
                Note("由末端扣除一般品。新增貨物採初始品質、成本 0。保留金幣、任務與其他品項。"),
                Split(ActionButton("核對批次",Verify),accept),result)));
        }
        var net=string.Join("\n",diff.Unavailable.Concat(diff.Changes));
        if (draftHold!=null)
            return new SaveEditor(this,row,"同槽草稿總表","未查明時保留草稿與備份。確認僅部分完成時，先記錄再捨棄草稿，從本次備份還原。",
                Stack(Card(Note(draftHold,Dark)),Card(Note(summary,Dark))),Prepare,review:true);
        var form=Stack(Split(Note("先核對候選，再回到總表整批寫回。僅能從末項撤回，重做依原順序。",Dark),
            ActionButton("批次準備",Open),70),box,
            Card(Note("已存至草稿淨差　·　可辨識欄位 "+diff.Changes.Length+" 項\n"+net,Dark)),
            Card(Note("依賴次序與其他欄位\n"+summary,Dark)));
        editor=new SaveEditor(this,row,"同槽草稿總表","整批寫回只備份一次。下次讀取此槽生效，可從備份還原整槽。",
            form,Prepare,review:true);
        return editor;
    }
}
