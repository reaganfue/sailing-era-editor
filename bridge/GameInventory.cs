using System;
using System.Diagnostics;
using System.Threading;
using Client.Manager;
using Client.PlayerStore;
using Gyyx.Template;
using UnityEngine.SceneManagement;

namespace SailingEra;

// 只在 Unity 主執行緒存取。存檔槽號和進度 Guid 都可能在重讀同槽時重複使用。
internal sealed class GameInventory : ILiveInventoryGame, IDisposable
{
    private readonly record struct Identity(int Load, int Slot, int Scene, long Save, IntPtr Player,
        IntPtr Bag, int Hero, int Port, bool CanGive);

    private PlayerDataManager? manager;
    private Il2CppSystem.Action<int, bool>? onInit;
    private int generation;
    private Identity previous;
    private Guid session;

    private void Loaded(int slot, bool created) => Interlocked.Increment(ref generation);

    internal void Invalidate() => session = Guid.Empty;

    // 監看期間每幀只核對身分，避免兩次管道輪詢之間切場又切回而沿用舊預覽。
    internal void Observe()
    {
        if (session == Guid.Empty) return;
        try
        {
            if (Current(out _) != previous) Invalidate();
        }
        catch (Exception ex)
        {
            Invalidate();
            Trace.TraceWarning($"當局監看中斷，背包預覽已作廢（{ex.GetType().Name}）。");
        }
    }

    private Identity? Current(out PlayerBagDB? bag)
    {
        bag = null;
        if (!GameManager.IsPlayerInGame || GameManager.IsEntering || GameManager.IsInEnding ||
            GameManager.IsGameOver || !PlayerDataManager.IsInitialized) return null;
        var active = PlayerDataManager.Instance;
        if (active == null) return null;
        if (manager == null || manager.WasCollected || manager.Pointer != active.Pointer)
        {
            Dispose();
            onInit = new Action<int, bool>(Loaded);
            active.add_OnInitPlayerData(onInit);
            manager = active;
        }

        int load = Volatile.Read(ref generation);
        var data = active.Data;
        bag = data?.PlayerBag;
        var roles = data?.PlayerRole;
        var port = data?.PlayerPort;
        var container = bag?.ItemBag;
        if (data == null || bag == null || roles == null || port == null || container == null) return null;

        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded) return null;
        int hero = roles.GetMainRole();
        var world = Core.SceneSystem.SceneManager._instance;
        // 吉達港實測 IsStayInPort 可為 false。顯示依場景判斷，發放仍須通過下方原有檢查。
        bool inPort = port.IsStayInPort || world?.IsInHarborScene == true;
        int portId = inPort ? port.StayInPortId : 0;
        if (hero <= 0 || !roles.IsContainRole(hero) || (inPort && portId <= 0)) return null;
        bool canGive = inPort == port.IsStayInPort && world != null && world.IsSceneEntered && !world.IsInLoadingOrStarting &&
            (inPort ? world.IsInHarborScene : world.IsInOceanScene) &&
            !port.IsInLandExplore && data.PlayerBattle?.IsInBattle == false;
        return new Identity(load, active.CurrentRunDataIndex, scene.handle, data.Guid, data.Pointer,
            container.Pointer, hero, portId, canGive);
    }

    private Guid Session(Identity identity)
    {
        if (session == Guid.Empty || previous != identity)
        {
            session = Guid.NewGuid();
            previous = identity;
        }
        return session;
    }

    internal (Guid SessionId, int HeroId, int PortId, bool Ready)? Player()
    {
        if (Current(out _) is not { } identity)
        {
            Invalidate();
            return null;
        }
        return (Session(identity), identity.Hero, identity.Port, identity.CanGive);
    }

    // 只有確認一格一件、已有同款且背包兩層容量與實際格數吻合，才能把空格換算成件數。
    private static int? Room(PlayerBagDB bag, int item, int count)
    {
        if (!LiveInventory.Supports(item) || count <= 0 || !GameBagDisplay.CanGive()) return null;
        var template = TemplateManager.GetItem(item);
        if (template == null || template.tid != item || template.pileNum != 1 ||
            template.only != 0 || template.discardable != 1) return null;
        var container = bag.ItemBag;
        var entries = container?.Items;
        if (container == null || entries == null) return null;
        int used = entries.Count, capacity = bag.Capacity;
        if (used < count || used > capacity || capacity != container.Capacity ||
            bag.GetFreeCapacity() != capacity - used) return null;
        int found = 0;
        for (int i = 0; i < used; ++i)
        {
            var entry = entries[i];
            if (entry == null) return null;
            if (entry.ItemId != item) continue;
            if (entry.Number != 1 || entry.IsCommerce || entry.IsSuper || entry.GetMaxPipeNum() != 1)
                return null;
            ++found;
        }
        return found == count ? capacity - used : null;
    }

    internal InventoryReading? Read(int item) => Read(item, out _);

    private InventoryReading? Read(int item, out PlayerBagDB? bag)
    {
        if (Current(out bag) is not { } identity || bag == null)
        {
            Invalidate();
            return null;
        }
        var id = Session(identity);
        int count = bag.GetItemAmount(item);
        int? room = null;
        if (identity.CanGive)
        {
            try { room = Room(bag, item, count); }
            catch (Exception ex)
            {
                Trace.TraceWarning($"無法核對背包容量，僅供查閱（{ex.GetType().Name}）。");
            }
        }
        int? visible = room.HasValue ? GameBagDisplay.VisibleCount(item, count) : null;
        if (count < 0 || identity.Load != Volatile.Read(ref generation))
        {
            Invalidate();
            return null;
        }
        return new InventoryReading(id, identity.Hero, identity.Port, "背包", count, room, visible);
    }

    public BagView? Read(ItemTarget target)
    {
        if (session == Guid.Empty || target.SessionId != session || target.ContainerId != "背包") return null;
        var current = Read(target.ItemTid);
        return current == null || current.SessionId != target.SessionId ? null :
            new BagView(target, current.Count, current.Room, current.VisibleCount);
    }

    public bool TryGive(GiveItem request)
    {
        var target = request.Target;
        if (session == Guid.Empty || session != target.SessionId || target.ContainerId != "背包" ||
            request.Quantity <= 0 || request.Quantity > request.Room || !LiveInventory.Supports(target.ItemTid))
            return false;
        var before = Read(target.ItemTid, out var bag);
        if (bag == null || before == null || before.SessionId != target.SessionId ||
            before.Count != request.Before || before.Room != request.Room ||
            (before.VisibleCount is int shown && shown != before.Count)) return false;

        // Build 12609440 的 isLimit=true 逐件檢查空位。原生回傳 false 時仍可能已取得部分物品。
        // 一旦呼叫就視為已送出，LiveInventory 必須繼續核對原當局庫存與畫面，不能自動重送。
        bag.AddItem(target.ItemTid, request.Quantity, true);
        return true;
    }

    public BagView? RefreshAndRead(ItemTarget target)
    {
        Observe();
        if (session == Guid.Empty || session != target.SessionId || target.ContainerId != "背包") return null;
        // AddItem 已通知遊戲刷新。強制重建模型會清除丟棄清單，等待原生刷新後再查單。
        return Read(target);
    }

    public void Dispose()
    {
        Invalidate();
        if (manager != null && !manager.WasCollected && onInit != null)
            manager.remove_OnInitPlayerData(onInit);
        manager = null;
        onInit = null;
    }
}
