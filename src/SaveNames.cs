using System.Globalization;
using System.Text;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // 船名可重複，商會另核對其他商港。此處只檢查新輸入的文字及實際序列化長度。
    private static void ValidateNameText(string name,string label,int byteLimit)
    {
        Require(!string.IsNullOrWhiteSpace(name) && name==name.Trim(),$"請輸入{label}，開頭與結尾不可有空白。");
        Require(name.Length<=byteLimit && Encoding.UTF8.GetByteCount(name)<=byteLimit,
            $"{label}限 {byteLimit} 個 UTF-8 位元組。");
        bool visible=false;
        foreach (var rune in name.EnumerateRunes())
        {
            var category=Rune.GetUnicodeCategory(rune);
            Require(rune!=Rune.ReplacementChar && category is not (UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator),
                $"{label}含控制字元、不可見格式或無效文字。");
            if (!Rune.IsWhiteSpace(rune) && category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark))
                visible=true;
        }
        Require(visible,$"{label}須有可見文字。");
    }
}
