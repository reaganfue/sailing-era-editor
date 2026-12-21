using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    // 世界頁只傳遞已核對的單項。檔案寫入、二次確認、備份與還原仍共用 SaveEditor。
    private void OfferSingle(Panel actions,SaveFile file,SlotRow disk,WorldChange? scope,byte[] preview)
    {
        if (worldGroup!=TrialPage || worldSpoilers!=2 || worldSaved || draft.Count!=0 || disk.Index==null ||
            scope==null || !WorldGate.Check(scope).FileVerified || disk.Snapshot is not { } snapshot ||
            Game.ReadOnlyReason(snapshot.GameDataPath)!=null) return;
        try { snapshot.CheckSingle(); }
        catch (IOException ex) { actions.Children.Add(Note(ex.Message,"#A05625")); return; }
        var notice=Note("僅將這一項帶到存檔編輯器。請核對明細，確認後才會備份並寫回。",Teal);
        Button open=null!;
        void CheckSelection()
        {
            if (!open.IsVisible || !actions.Children.Contains(open) || draft.Count!=0 || worldSaved ||
                worldGroup!=TrialPage || worldSpoilers!=2 || selected?.Snapshot!=snapshot || file!=disk.File)
                throw new InvalidDataException("選取或草稿已變動，請重新試算。");
            CheckWorldSource(file,disk);
            snapshot.CheckSingle();
        }
        SavePlan Prepare()
        {
            CheckSelection();
            var plan=PrepareSingle(file,scope);
            if (!plan.Build().AsSpan().SequenceEqual(preview))
                throw new InvalidDataException("單項內容與試算不符，請重新核對。");
            plan.Verify(preview);
            return plan with {Build=()=>preview.ToArray(),ConfirmBeforeApply=true,CheckSelection=CheckSelection};
        }
        open=ActionButton("前往單項編輯器",()=>
        {
            try
            {
                var pending=Prepare();
                Edit(row=>new SaveEditor(this,row,"單項修改　·　"+scope.Field,
                    $"檔案槽 {disk.Slot}　{disk.Name}　{disk.Location}　·　不併入草稿",
                    Card(Note(pending.Summary,Dark)),Prepare,canStage:false,showDetails:false));
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                notice.Text=ex.Message;
                open.IsEnabled=false;
            }
        });
        actions.Children.Add(notice);
        actions.Children.Add(open);
    }

    internal static SavePlan PrepareSingle(SaveFile file,WorldChange scope)
    {
        const string refused="版本、角色或條件已變動，請重新核對單項差異。";
        string? build=Game.Build();
        if (file.Hero!=scope.Hero || build!=Game.Supported || build!=scope.Build || !WorldGate.Check(scope).FileVerified)
            throw new InvalidDataException(refused);
        if (scope.Field.Kind=="好感度")
        {
            var state=file.ReadSocialStates().SingleOrDefault(s=>s.Person.Id==scope.Person);
            if (state==null || WorldGate.Favor(build,file.Hero,state,scope.After)!=scope)
                throw new InvalidDataException(refused);
            var p=state.Person;
            return new($"{WorldPorts.Name(p.Port)}　{SocialName(p.Id)} #{p.Id}　好感度 {p.Favor} → {scope.After}\n"+
                $"已完成 {p.CompletedStages} 階段（不變）。不改線索、送禮及獎勵。跨過門檻可能略過互動，請進入酒館親自交談。",
                ()=>file.WithFavor(p,scope.After),bytes=>file.VerifyFavor(bytes,p,scope.After),ConfirmBeforeApply:true);
        }
        var book=DiscoveryCatalog.Current.Books.SingleOrDefault(b=>b.Id==scope.Context);
        if (book==null || file.ReadBookEntries().SingleOrDefault(b=>b.Id==book.Id)?.UnreadWithoutClue!=true)
            throw new InvalidDataException(refused);
        var reader=BookReader.ForBook(file,book).SingleOrDefault(r=>r.Role.Id==scope.Person);
        if (reader==null || WorldGate.Reading(build,file.Hero,book.Id,reader,
            reader.Targets.Where(t=>ReadingKey(t)==scope.Field).ToArray())!=scope)
            throw new InvalidDataException(refused);
        var plan=PrepareReadingTrial(file,book.Id,scope.Person,[scope.Field]);
        return plan with {ConfirmBeforeApply=true};
    }
}
