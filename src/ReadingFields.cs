using System.IO;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // ReadRoles 將省略的技能數值讀作 0。先用角色編輯的原有檢查確認欄位可寫，不建立候選主檔。
    internal bool CanPrepareReadingField(int roleId,RoleChange change)
    {
        try
        {
            _=PlanRoleWrites(roleId,[change],out _,out _);
            return true;
        }
        catch (InvalidDataException) { return false; }
    }
}
