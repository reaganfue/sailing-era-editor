using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static Dictionary<int,ShipDuty> ShipDuties(SaveFile file, out string? issue)
    {
        issue = null;
        try { return file.ReadShipDuties(); }
        catch (InvalidDataException ex)
        {
            issue = "無法核對職務。" + ex.Message;
            return new();
        }
    }

    private static string DutyDetails(ShipDuty? duty, bool compact = false)
    {
        if (duty == null) return "待命　·　尚未派任艙位";
        var ship = duty.Ship;
        string post = $"{duty.Title}　·　{PositionName(duty.Cabin.Position)} {duty.Cabin.Name}";
        string vessel = $"編隊 {duty.Index + 1:00}　{(ship.Flagship ? "旗艦" : "僚艦")}「{ship.Name}」";
        if (compact && duty.JobId != 1) return $"{post}　·　{vessel}　·　{ship.Type.Name} #{ship.ShipId}";
        return $"{post}\n{vessel}\n船型　{ship.Type.Name} #{ship.ShipId}\n船隻識別碼 {ship.Guid}";
    }

    private FrameworkElement OfficerPost(SaveFile file, RoleInfo role, ShipDuty? duty)
    {
        var status = Note(DutyDetails(duty), Dark);
        if (duty?.JobId == 1) return Stack(status, Note("船長職務僅供查閱。", Teal));
        try
        {
            var assignment = file.ReadOfficerAssignment(role.Id);
            if (assignment.LockReason != null)
                return Stack(status, Note(assignment.LockReason));
            var change = ActionButton("職務派任", () =>
            {
                if (roleId == role.Id && selected?.File == file)
                    Edit(row => OfficerEditor(row, assignment));
            }, true);
            return Stack(Split(LabelText("目前職務", 13, Teal, true), change, gap: 5), status);
        }
        catch (InvalidDataException ex) { return Stack(status, Note("無法核對派任。" + ex.Message)); }
    }

    private SaveEditor OfficerEditor(SlotRow row, OfficerAssignment assignment)
    {
        static string Person(int id) => $"{RoleNames.Hero(id)}  #{id}";
        string name = Person(assignment.RoleId);
        var file = row.File!;
        var current = assignment.Current;
        var targets = assignment.Targets;
        var options = targets.Select(p => p.PersonId == 0 ? $"派入　{PostTitle(p)}　·　空位" :
            $"交換　{PostTitle(p)}　·　{Person(p.PersonId)}").ToList();
        options.Insert(0, "選擇旗艦職務");
        if (current != null) options.Add("撤任　回到待命，保留隊員身分");
        var menu = Menu("固定同伴派任", options);
        menu.SelectedIndex = 0;
        var preview = Note("", Teal);
        CrewPost? Target()
        {
            int i = menu.SelectedIndex - 1;
            if (i >= 0 && i < targets.Length) return targets[i];
            if (i == targets.Length && current != null) return null;
            throw new InvalidDataException("請選擇派任、交換或撤任。");
        }
        string Describe(CrewPost? to)
        {
            string change = $"{name}　{PostTitle(current)} → {PostTitle(to)}";
            if (to is { PersonId: > 0 }) return change + $"\n{Person(to.PersonId)}　{PostTitle(to)} → {PostTitle(current)}";
            return current == null ? change : change + $"\n{PostTitle(current)} 將空出。";
        }
        const string scope = "只列出可派任的空位及可互換的固定同伴。主角、船長及酒館雇員受保護。";
        const string note = "保留船型、艙室種類、裝備、技能及艦隊歷練。讀取此槽後請在遊戲中核對任職與加成。";
        preview.Text = scope;
        menu.SelectionChanged += (_,_) => preview.Text = menu.SelectedIndex > 0 ? Describe(Target()) : scope;
        var panel = Stack(Split(LabelText(name,18,Dark,true), Badge(PostTitle(current))),
            Line(Note($"旗艦　{assignment.ShipName}", Dark)),
            Line(Split(LabelText("派任操作"), menu, 20)), Line(preview), Note(note));
        SavePlan Prepare()
        {
            var target = Target();
            string summary = $"旗艦　{assignment.ShipName}　·　船隻識別碼 {assignment.ShipGuid}\n\n{Describe(target)}\n\n{note}";
            return new(summary, () => file.WithOfficerAssignment(assignment, target),
                bytes => file.VerifyOfficerAssignment(bytes, assignment, target));
        }
        return new(this, row, "固定同伴職務派任", "派任會同步更新同伴職務和艙室任職者。交換前請核對兩人的去向。",
            Card(panel), Prepare, 840, 535);
    }
}
