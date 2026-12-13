using System;
using System.Collections.Generic;
using System.Diagnostics;
using Client.UILogic.UIBag;

namespace SailingEra;

internal static class GameBagDisplay
{
    internal static bool CanGive()
    {
        if (!UIBagCtrl.IsInitialized) return true;
        var ctrl = UIBagCtrl.Instance;
        if (ctrl == null) return false;
        if (!ctrl.IsOpen()) return true;
        var model = ctrl.Model;
        return model != null && !model.IsMulti && (model.DiscardList?.Count ?? 0) == 0;
    }

    // 這批物品一件一格。只計算目前分類、在捲動視窗內、已渲染相符圖示的物品格。
    // 背包關閉或資料與畫面尚未同步時，不能用庫存數冒充畫面數。
    internal static int? VisibleCount(int item, int count)
    {
        try
        {
            if (!UIBagCtrl.IsInitialized) return null;
            var ctrl = UIBagCtrl.Instance;
            if (ctrl == null || !ctrl.IsOpen()) return null;
            var model = ctrl.Model;
            var view = ctrl.View;
            if (model == null || model.IsDirty || view == null || !view.IsOnFocused || !view.Ready()) return null;
            var groups = model.BagGroupList;
            int group = model.GroupIndex;
            if (groups == null || group < 0 || group >= groups.Count) return null;
            var items = groups[group]?.ItemList;
            var list = view.UIContent?.listSlot;
            if (items == null || !Shown(list) || list!.numItems != items.Count) return null;
            int matches = 0;
            var seen = new HashSet<int>();
            for (int i = 0; i < list.numChildren; i++)
            {
                var child = list.GetChildAt(i);
                if (!Shown(child) || !list.IsChildInView(child)) continue;
                int index = list.ChildIndexToItemIndex(i);
                if (index < 0 || index >= items.Count || !seen.Add(index)) return null;
                var template = items[index]?.ItemTemplate;
                if (template == null) return null;
                if (template.tid != item) continue;
                var slot = child.TryCast<Bag.UIbtnSlot>()?.compSlotCommon?.TryCast<Common.UIcompSlotCommon>();
                var icon = slot?.loaderIcon;
                if (!Shown(slot) || !Shown(icon) || icon!.texture == null ||
                    string.IsNullOrWhiteSpace(template.icon) || icon.url != template.icon) return null;
                matches++;
            }
            return matches > 0 && matches == count ? matches : null;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"無法核對物品圖示（{ex.GetType().Name}）。");
            return null;
        }
    }

    private static bool Shown(FairyGUI.GObject? element) =>
        element != null && !element.isDisposed && element.onStage && element.visible &&
        element.internalVisible && element.internalVisible2 && element.alpha > 0;
}
