using System;
using System.Threading;
using Client.Manager;
using UnityEngine.SceneManagement;

namespace SailingEra;

// 只在遊戲主執行緒查詢。存檔槽號和進度 Guid 都可能在重讀同槽時重複使用。
internal sealed class GameInventory : IDisposable
{
    private PlayerDataManager? manager;
    private Il2CppSystem.Action<int, bool>? onInit;
    private int generation;
    private (int Load, int Slot, int Scene, long Guid, IntPtr Player, IntPtr Bag) previous;
    private Guid session;

    private void Loaded(int slot, bool created) => Interlocked.Increment(ref generation);

    internal InventoryReading? Read(int item)
    {
        if (!GameManager.IsPlayerInGame || GameManager.IsEntering || GameManager.IsInEnding ||
            GameManager.IsGameOver || !PlayerDataManager.IsInitialized)
        {
            session = Guid.Empty;
            return null;
        }
        var active = PlayerDataManager.Instance;
        if (active == null) return null;
        if (manager == null || manager.WasCollected || manager.Pointer != active.Pointer)
        {
            Dispose();
            onInit = new Action<int, bool>(Loaded);
            active.add_OnInitPlayerData(onInit);
            manager = active;
        }

        var data = active.Data;
        var bag = data?.PlayerBag;
        var roles = data?.PlayerRole;
        var port = data?.PlayerPort;
        var container = bag?.ItemBag;
        if (data == null || bag == null || roles == null || port == null || container == null) return null;

        int load = Volatile.Read(ref generation);
        var identity = (load, active.CurrentRunDataIndex,
            SceneManager.GetActiveScene().handle, data.Guid, data.Pointer, container.Pointer);
        if (session == Guid.Empty || previous != identity)
        {
            session = Guid.NewGuid();
            previous = identity;
        }
        int hero = roles.GetMainRole();
        bool inPort = port.IsStayInPort;
        int portId = inPort ? port.StayInPortId : 0;
        if (hero <= 0 || !roles.IsContainRole(hero) || (inPort && portId <= 0)) return null;
        int count = bag.GetItemAmount(item);
        if (count < 0 || load != Volatile.Read(ref generation)) return null;

        // GetFreeCapacity 與物品的 pileNum 單位尚待實測，不以空格數推算可加入件數。
        return new InventoryReading(session, hero, portId, "背包", count, null);
    }

    public void Dispose()
    {
        session = Guid.Empty;
        if (manager != null && !manager.WasCollected && onInit != null)
            manager.remove_OnInitPlayerData(onInit);
        manager = null;
        onInit = null;
    }
}
