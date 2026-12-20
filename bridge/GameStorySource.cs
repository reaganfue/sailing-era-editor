using System;
using System.Threading;
using Client.Manager;
using Client.PlayerStore;
using UnityEngine.SceneManagement;

namespace SailingEra;

// 獨立的讀檔觀察者。只在攻略服務的 Unity Update 取當幀來源，離開連線即解除。
internal sealed class GameStorySource : IDisposable
{
    private PlayerDataManager? manager;
    private Il2CppSystem.Action<int, bool>? onInit;
    private int generation;

    private void Loaded(int slot, bool created) => Interlocked.Increment(ref generation);

    internal (GameStoryIdentity, object)? Current()
    {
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
            Interlocked.Increment(ref generation);
        }

        int load = Volatile.Read(ref generation);
        var data = active.Data;
        var roles = data?.PlayerRole;
        var port = data?.PlayerPort;
        var world = Core.SceneSystem.SceneManager._instance;
        var scene = SceneManager.GetActiveScene();
        if (data == null || roles == null || port == null || world == null ||
            !scene.IsValid() || !scene.isLoaded || !world.IsSceneEntered || world.IsInLoadingOrStarting ||
            world.IsInHarborScene == world.IsInOceanScene || world.CurScene() is not { } current) return null;
        int hero = roles.GetMainRole();
        // 已知有港內 IsStayInPort 為 false 的樣本，以載入完成的場景核對。
        int location = world.IsInHarborScene ? port.StayInPortId : 0;
        if (hero <= 0 || !roles.IsContainRole(hero) || world.IsInHarborScene && location <= 0) return null;
        var identity = new GameStoryIdentity(load, active.CurrentRunDataIndex, scene.handle, data.Guid,
            data.Pointer, current.Pointer, data.PlayerTask?.Pointer ?? IntPtr.Zero, hero, location);
        if (load != Volatile.Read(ref generation)) return null;
        return (identity, data);
    }

    public void Dispose()
    {
        if (manager != null && !manager.WasCollected && onInit != null)
            manager.remove_OnInitPlayerData(onInit);
        manager = null;
        onInit = null;
    }
}
