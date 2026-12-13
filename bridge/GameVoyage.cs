using System;
using Client.Manager;
using Client.Utils;
using Client.WorldLogic.PlayerSailing;
using Client.WorldLogic.Scenes;
using Client.WorldLogic.Scenes.Ocean.Configuration;
using Client.WorldLogic.Scenes.SceneState;

namespace SailingEra;

// 航行監看與背包連線各自追蹤讀檔事件，停止其中一項不會作廢另一項。
internal sealed class GameVoyage : IVoyageGame, IDisposable
{
    private readonly GameInventory player = new();

    public float Speed
    {
        get => TimeScaleUtil.GetTimeScale();
        set => TimeScaleUtil.SetTimeScale(value, false);
    }

    public Voyage? Read()
    {
        if (player.Player() is not { } current) return null;
        var currency = PlayerDataManager.Instance?.Data?.PlayerCurrency;
        if (currency == null) return null;

        ISupplyLock? supply = null;
        string blocked = current.PortId != 0 ? "港內可查閱金幣與水糧，出港後可調整航行。" :
            !current.Ready ? "切場、陸地探險或戰鬥中，暫停航行控制。" :
            CheckSailing(out supply);
        return new Voyage(current.SessionId, current.HeroId, current.PortId,
            currency.GetCoinCurrencyAmount(), currency.GetSupplyCurrencyAmount(), blocked, supply);
    }

    private static string CheckSailing(out ISupplyLock? supply)
    {
        supply = null;
        var world = Core.SceneSystem.SceneManager._instance;
        if (world == null || !world.IsInOceanScene || !world.IsSceneEntered || world.IsInLoadingOrStarting)
            return "等待進入海上航行場景。";
        var ocean = world.CurScene()?.TryCast<OceanScene>();
        var active = OceanScene.Current;
        if (ocean == null || active == null || active.Pointer != ocean.Pointer || !ocean.IsEntered ||
            ocean._sceneState == null)
            return "海上場景尚未就緒。";
        if (ocean.IsInBattle || ocean.SceneStateType != SceneStateType.Sailing)
            return "僅在一般航行時可調整，海戰與過場期間暫停控制。";
        if (GameManager.IsGamePaused) return "遊戲暫停中。";
        if (StoryManager.IsInitialized)
        {
            var story = StoryManager.Instance;
            if (story == null || story.IsTalkWaiting || story.IsTalkPlaying || story.IsTalkWaitToPlay ||
                story._isCGLoader || !string.IsNullOrEmpty(story._curCgId))
                return "劇情或對話期間暫停航行控制。";
        }

        var manager = ocean.PlayerTeamSailingMgr;
        if (manager != null && !manager.WasCollected) supply = new SupplyLock(manager);
        return "";
    }

    // OnEnterNewDay 同時讀取場景實例和共用設定。只持有原實例，切場復原時不查新船隊。
    private sealed class SupplyLock : ISupplyLock
    {
        private readonly PlayerTeamSailingStatusManager manager;
        public IntPtr Identity { get; }
        private bool Valid => !manager.WasCollected && manager.Pointer == Identity && Identity != IntPtr.Zero;

        internal SupplyLock(PlayerTeamSailingStatusManager manager)
        {
            this.manager = manager;
            Identity = manager.Pointer;
        }

        public bool Locked
        {
            get => Valid && manager.Debug_LockSupply;
            set
            {
                if (Valid) manager.Debug_LockSupply = value;
            }
        }

        public bool External
        {
            get
            {
                if (!Valid || !OceanConfigManager.IsInitialized) return true;
                var config = OceanConfigManager.Instance?.sailingConfig;
                return config == null || config.lockSupply;
            }
        }
    }

    public void Dispose() => player.Dispose();
}
