using System;
using Client.Manager;
using Client.PlayerStore;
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
        var ocean = OceanScene.Current;
        var team = PlayerDataManager.Instance?.Data?.PlayerShipHold?.PlayerShipTeam;
        var world = Core.SceneSystem.SceneManager._instance;
        bool atSea = current.PortId == 0 && world != null && world.IsInOceanScene && world.IsSceneEntered &&
            !world.IsInLoadingOrStarting && ocean != null && ocean.IsEntered && ocean._sceneState != null &&
            world.CurScene()?.Pointer == ocean.Pointer && !GameManager.IsGamePaused &&
            (blocked.Length == 0 || ocean.SceneStateType == SceneStateType.OceanBattle);
        IPlayerHulls? hulls = atSea && team != null && !team.WasCollected
            ? new PlayerHulls(team, OceanConfigManager.IsInitialized ? OceanConfigManager.Instance?.sailingConfig : null)
            : null;
        return new Voyage(current.SessionId, current.HeroId, current.PortId,
            currency.GetCoinCurrencyAmount(), currency.GetSupplyCurrencyAmount(), blocked, supply, hulls);
    }

    private sealed class PlayerHulls : IPlayerHulls
    {
        private readonly PlayerShipTeamData team;
        private readonly OceanSailingConfig? config;
        internal PlayerHulls(PlayerShipTeamData team, OceanSailingConfig? config)
        {
            this.team = team;
            this.config = config;
            Identity = team.Pointer;
        }

        public IntPtr Identity { get; }

        // 不修改陣營、旗艦或 NPC 篩選。未限定玩家全艦隊時只維護玩家自己的船體資料。
        public bool PlayerOnly => config != null && !config.WasCollected && config.lockForPlayer &&
            !config.lockForNpc && config.lockForFlagship && config.lockForNonFlagship &&
            OceanConfigManager.IsInitialized && OceanConfigManager.Instance?.sailingConfig?.Pointer == config.Pointer;

        public bool Locked
        {
            get => config != null && !config.WasCollected && config.lockBoatHP;
            set
            {
                if (config != null && !config.WasCollected && (!value || PlayerOnly)) config.lockBoatHP = value;
            }
        }

        public bool Maintain(bool aging, bool repair)
        {
            if (team.WasCollected || team.Pointer != Identity || Identity == IntPtr.Zero ||
                PlayerDataManager.Instance?.Data?.PlayerShipHold?.PlayerShipTeam?.Pointer != Identity) return false;
            var ships = team.Ships;
            if (ships == null || ships.Count is < 1 or > 64) return false;
            for (int i = 0; i < ships.Count; i++)
            {
                var hp = ships[i]?.HPProperty;
                if (hp == null || hp.WasCollected) return false;
                int now = hp.CurData, max = hp.MaxData, origin = hp.OriginData;
                if (now <= 0 || now > max || origin <= 0) continue;
                if (aging && max < origin)
                {
                    hp.MaxData = origin;
                    if (hp.MaxData != origin) return false;
                    max = origin;
                }
                if (repair && now < max)
                {
                    hp.CurData = max;
                    if (hp.CurData != max) return false;
                }
            }
            return true;
        }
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
