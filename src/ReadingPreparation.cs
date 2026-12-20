using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

// 每個關鍵詞的門檻各自列於書籍詳細資料。同一個人只需將同項能力補至其中最高需求。
internal sealed record ReadingTarget(int Type,int Id,int Value,string Text,bool Selectable)
{
    internal string Label=>Type switch { 0=>$"新增語言 {Id}", 1=>$"屬性 {Id}", _=>$"技能 {Id}" };
}

internal sealed record BookReader(RoleInfo Role,RoleLanguages Languages,ReadingTarget[] Targets)
{
    public override string ToString()
    {
        string capacity=Languages.Known.All(RoleLanguages.Recognized) ? $"語言空位 {Languages.Free}" : "語言紀錄未核對";
        return $"{Role.Name} #{Role.Id}　·　{capacity}　·　可調整 {Targets.Count(t=>t.Selectable)} 項";
    }

    internal static BookReader[] ForBook(SaveFile file,ReadingBook book)
    {
        var roster=file.ReadRoleLanguages().Where(r=>r.InTeam).ToDictionary(r=>r.RoleId);
        var terms=book.Terms.SelectMany(t=>t.Requirements).GroupBy(r=>(r.Type,r.Id))
            .Select(g=>g.MaxBy(t=>t.Value)!).ToArray();
        if (terms.Any(t=>t.Type is not (1 or 2) || t.Value<0) ||
            book.Languages.Length!=1 || !RoleLanguages.Recognized(book.Languages[0]))
            throw new InvalidDataException("本書的語言或關鍵詞條件無法核對。");
        BookReader Describe(RoleInfo role)
        {
            var person=roster[role.Id];
            int id=book.Languages[0];
            bool known=person.Known.Contains(id);
            string note=known ? "已掌握" : !person.Known.All(RoleLanguages.Recognized) ? "語言紀錄未核對，保留所有語言" :
                person.Free==0 ? "沒有可用空位，保留所有語言" :
                $"未掌握 → 新增　·　語言 {person.Known.Length} → {person.Known.Length+1} 種";
            var fields=new List<ReadingTarget>
            {
                new(0,id,1,$"{RoleLanguages.Name(id)}　{note}",!known && person.Free>0)
            };
            foreach (var term in terms)
            {
                var skill=term.Type==2 ? role.Skills.SingleOrDefault(s=>s.Id==term.Id) : null;
                var stat=term.Type==1 ? role.Stats.SingleOrDefault(s=>s.Id==term.Id) : null;
                int? value=skill?.Value??stat?.Value;
                bool supported=value is >=0 && (skill!=null && skill.DirectLevel==null && skill.Id is >=101 and <=122 and not (107 or 112)
                    || stat!=null && stat.Id is >=1 and <=5);
                if (supported && value<term.Value)
                    supported=file.CanPrepareReadingField(role.Id,new(term.Type==2 ? RoleValue.Skill : RoleValue.Stat,term.Id,term.Value));
                string name=skill?.Name??stat?.Name??$"條件 #{term.Id}";
                string text=!supported ? $"欄位未核對，需求 {term.Value}" :
                    value>=term.Value ? $"已達需求 {value} / {term.Value}，保留原值" : $"{value} → {term.Value}";
                fields.Add(new(term.Type,term.Id,term.Value,$"{name}　{text}",supported && value<term.Value));
            }
            return new(role,person,fields.ToArray());
        }
        return file.ReadRoles().Where(r=>roster.ContainsKey(r.Id)).Select(Describe).ToArray();
    }
}

public partial class BridgeWindow
{
    private static SavePlan ReadingPlan(SaveFile file,int id,ReadingTarget[] selected,string summary)
    {
        var changes=selected.Where(t=>t.Type!=0)
            .Select(t=>new RoleChange(t.Type==2 ? RoleValue.Skill : RoleValue.Stat,t.Id,t.Value)).ToArray();
        var additions=selected.Where(t=>t.Type==0).Select(t=>new LanguageAddition(id,[t.Id])).ToArray();
        SaveFile WithSkills()=>changes.Length==0 ? file : new SaveFile(file.WithRoleChanges(id,changes),file.Slot);
        byte[] Build()=>additions.Length==0 ? file.WithRoleChanges(id,changes) : WithSkills().WithRoleLanguages(additions);
        void Verify(byte[] data)
        {
            if (additions.Length==0) file.VerifyRoleChanges(data,id,changes);
            else WithSkills().VerifyRoleLanguages(data,additions);
        }
        return new(summary,Build,Verify);
    }

    private SaveEditor ReadingEditor(SlotRow row,DiscoveryEntry entry)
    {
        var file=row.File!;
        var book=DiscoveryCatalog.Current.Books.SingleOrDefault(b=>b.Id==entry.Id)
            ?? throw new InvalidDataException("找不到對應書籍。");
        var readers=BookReader.ForBook(file,book);
        var menu=Menu("閱讀隊員",readers);
        var choices=new StackPanel();
        var single=new CheckBox { Content="單項連動核對　·　完整流程，含其他書籍及任務",Margin=new Thickness(0,8,0,5) };
        AutomationProperties.SetName(single,"單項連動核對");
        bool Eligible(BookReader reader,ReadingTarget target)=>
            book.Id==70001 && reader.Role.Id==131 && target.Selectable && (target.Type switch
            {
                0=>target.Id==11 && reader.Languages.Known.All(RoleLanguages.Recognized),
                2=>target.Id==116 && target.Value==2 && reader.Role.Skills.Any(s=>s.Id==116 && !s.Omitted && s.Value==1),
                _=>false
            });
        var fields=new Dictionary<ReadingTarget,CheckBox>();
        string title=$"{book.Name} #{book.Id}　·　{entry.State}";
        const string scope="只調整指定隊員勾選的項目。保留全隊歷練、技能點、讀書紀錄、線索與獎勵。閱讀與解謎須在遊戲內進行。";
        void Update()
        {
            single.IsChecked=false;
            fields.Clear();
            choices.Children.Clear();
            if (menu.SelectedItem is not BookReader reader)
            {
                choices.Children.Add(Note("選擇一位同行固定隊員，核對此人的語言與每項關鍵詞需求。"));
                return;
            }
            foreach (var target in reader.Targets)
            {
                if (!target.Selectable)
                {
                    choices.Children.Add(Line(Note(target.Text)));
                    continue;
                }
                var box=new CheckBox { Content=target.Text,IsChecked=false,Margin=new Thickness(0,6,0,6) };
                AutomationProperties.SetName(box,target.Label);
                fields.Add(target,box);
                choices.Children.Add(box);
            }
            if (fields.Keys.Any(t=>Eligible(reader,t)))
            {
                choices.Children.Add(single);
                choices.Children.Add(Note("勾選後一次只補拉丁語或地理一項。加入草稿、修改前都會先顯示影響，等你確認。",Teal));
            }
            if (fields.Count==0) choices.Children.Add(Line(Note("此人沒有可補的項目，可選擇其他隊員。",Teal)));
        }
        menu.SelectionChanged+=(_,_)=>Update();
        Update();
        var form=Card(Stack(LabelText(title,16,Dark,true),Line(Note(book.School)),Line(menu),
            Line(Note("下方只對照所選隊員。同一能力有多個門檻時取最高值，原值更高時保留。")),
            choices,Line(Note(scope,Teal))));
        SavePlan Prepare()
        {
            if (menu.SelectedItem is not BookReader reader) throw new InvalidDataException("請先選擇一名閱讀隊員。");
            var selected=fields.Where(pair=>pair.Value.IsChecked==true).Select(pair=>pair.Key).ToArray();
            if (selected.Length==0) throw new InvalidDataException("請勾選至少一項要調整的閱讀需求。");
            if (single.IsChecked==true)
            {
                if (selected.Length!=1 || !Eligible(reader,selected[0]))
                    throw new InvalidDataException("單項連動核對一次只選一項，限未學的拉丁語或地理 1 → 2。");
                var plan=PrepareReadingTrial(file,book.Id,reader.Role.Id,[ReadingKey(selected[0])]);
                return plan with
                {
                    ConfirmBeforeApply=true,
                    Summary="單項套用　·　加入草稿後可撤回、重做。確認修改會一併寫回同槽草稿。\n寫回前自動備份，下次在遊戲讀取此槽時生效。可從備份還原整槽。\n"+plan.Summary
                };
            }
            var summary=$"{title}\n{reader.Role.Name} #{reader.Role.Id}\n\n"+string.Join("\n",selected.Select(t=>t.Text))+"\n\n"+scope;
            return ReadingPlan(file,reader.Role.Id,selected,summary);
        }
        return new(this,row,"準備閱讀","只補到本書的設定需求，不會自動讀完或發放線索。",form,Prepare,830,620);
    }
}
