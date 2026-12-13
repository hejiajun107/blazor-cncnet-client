using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BlazorCncnetClient.Infrastructure.Options;
using CnCNetClient.Core;
using CnCNetClient.Domain.Multiplayer;
using CnCNetClient.Domain.Multiplayer.CnCNet;
using CnCNetClient.Tools;
using SixLabors.ImageSharp;

namespace BlazorCncnetClient.Infrastructure
{
    /// <summary>
    /// 遭遇战（Skirmish）服务（M4.5 spec §5.3）：本地对局的状态管理与配置持久化。
    /// 移植原版 <c>SkirmishLobby</c> 的数据与持久化逻辑（去 XNA）：
    /// 单个人类玩家 + 若干 AI 玩家，地图 / 游戏模式选择，AI 数量与难度配置，
    /// 开始游戏前校验合法性，并通过 <see cref="GameStartRequested"/> 交由
    /// <see cref="SkirmishLaunchService"/> 生成含 AI 的 spawn.ini 并启动游戏。
    /// </summary>
    public sealed class SkirmishService
    {
        /// <summary>遭遇战设置持久化路径（相对游戏目录，与原版一致）。</summary>
        public const string SETTINGS_PATH = "Client/SkirmishSettings.ini";

        /// <summary>最大玩家总数（含 AI，与原版 MAX_PLAYER_COUNT 一致）。</summary>
        public const int MaxPlayersConst = 8;

        /// <summary>可添加的 AI 玩家上限（人类玩家固定占 1 位）。</summary>
        public const int MaxAIPlayersConst = MaxPlayersConst - 1;

        /// <summary>状态变化（玩家 / AI / 地图 / 难度），驱动 UI 刷新。</summary>
        public event Action? Changed;

        /// <summary>开始游戏请求（SkirmishLaunchService 接此生成含 AI 的 spawn.ini 并启动游戏进程）。</summary>
        public event Action? GameStartRequested;

        private readonly MapLoader _mapLoader;
        private readonly GameCollection _gameCollection;
        private readonly Random _random;

        private readonly List<PlayerInfo> _aiPlayers = new();
        private SetupSnapshot? _setupBaseline;

        private sealed record PlayerSetup(int Side, int Color, int Start, int Team, int AILevel)
        {
            public static PlayerSetup FromPlayer(PlayerInfo player) =>
                new(player.SideId, player.ColorId, player.StartingLocation, player.TeamId, player.AILevel);
        }

        private sealed record SetupSnapshot(
            (string MapPath, string Mode)? Map,
            PlayerSetup? Human,
            PlayerSetup[] AIPlayers,
            string[] GameOptions,
            bool UseTeamStartMappings,
            (int Start, string Team)[] TeamStartMappings)
        {
            public bool Matches(SetupSnapshot other) =>
                Map == other.Map && Human == other.Human && AIPlayers.SequenceEqual(other.AIPlayers)
                && GameOptions.SequenceEqual(other.GameOptions)
                && UseTeamStartMappings == other.UseTeamStartMappings
                && TeamStartMappings.SequenceEqual(other.TeamStartMappings);
        }

        public CnCNetGame? LocalGame { get; }

        /// <summary>人类玩家（遭遇战固定唯一，名称随 ProgramConstants.PLAYERNAME）。</summary>
        public PlayerInfo? HumanPlayer { get; private set; }

        public GameModeMap? SelectedMap { get; private set; }
        public int RandomSeed { get; private set; }
        public int UniqueGameId { get; private set; }

        public IReadOnlyList<PlayerInfo> AIPlayers => _aiPlayers;

        /// <summary>是否已初始化（进入过遭遇战页，人类玩家已建立）。</summary>
        public bool IsActive => HumanPlayer is not null;

        public bool IsCoop => SelectedMap?.IsCoop ?? false;

        /// <summary>当前地图是否强制随机出生点（G3：出生点下拉禁用，全员随机出生）。</summary>
        public bool ForceRandomStarts => SelectedMap?.ForceRandomStartLocations ?? false;

        /// <summary>当前地图允许的最大玩家数（未选图时用通用上限）。</summary>
        public int MaxPlayers => SelectedMap?.MaxPlayers ?? MaxPlayersConst;

        /// <summary>本局阵营数量（spawn.ini 强制选项用，取 Sides 逗号分隔数量）。</summary>
        public int SideCount =>
            Math.Max(1, ClientConfiguration.Instance.Sides.Split(',', StringSplitOptions.RemoveEmptyEntries).Length);

        /// <summary>观战（Spectator）阵营索引 = 真实阵营数量（随机选项用负数标识，故观战仍位于最后一个非负索引）。</summary>
        public int SpectatorSideIndex => SideCount;

        /// <summary>人类玩家是否选择了观战（Spectator）阵营（G5）。</summary>
        public bool IsHumanSpectator => HumanPlayer is not null && HumanPlayer.SideId == SpectatorSideIndex;

        // ── 随机阵营选项（对齐原版 GameOptions.ini [RandomSelectors] + Random 语义） ──
        // 真实阵营索引保持 0..SideCount-1（观战 = SideCount），随机项用负数标识，避免与真实索引冲突：
        //   -1（RandomSideId）= 完全随机；-(i+2) = 第 i 个 [RandomSelectors] 选择器（如「随机盟军」）。

        /// <summary>「完全随机阵营」标识（每个真实阵营等概率）。</summary>
        public const int RandomSideId = -1;

        /// <summary>颜色「随机」选项（对齐原版：颜色下拉第 0 项为 Random，启动时按种子随机分配并避开已选颜色）。</summary>
        public const int RandomColorId = -1;

        /// <summary>自定义随机阵营选择器（GameOptions.ini [RandomSelectors]，名称 → Sides 索引集合）。</summary>
        public IReadOnlyList<(string Name, int[] Sides)> RandomSelectors => ClientConfiguration.Instance.RandomSelectors;

        /// <summary>自定义随机阵营选择器数量。</summary>
        public int RandomSelectorCount => RandomSelectors.Count;

        /// <summary>第 <paramref name="index"/> 个随机选择器（0 起）的标识。</summary>
        public static int RandomSelectorSideId(int index) => -(index + 2);

        public SkirmishService(MapLoader mapLoader, GameCollection gameCollection, Random random)
        {
            _mapLoader = mapLoader;
            _gameCollection = gameCollection;
            _random = random;

            LocalGame = _gameCollection.GameList.Find(g =>
                string.Equals(g.InternalName, ClientConfiguration.Instance.LocalGame, StringComparison.InvariantCultureIgnoreCase));
        }

        // ── 游戏选项（G7：复选/下拉，[GameOptions] 持久化 + spawn.ini/地图代码应用） ──

        /// <summary>
        /// 遭遇战游戏选项（复选 + 下拉）。声明式加载自 <c>Resources/SkirmishLobby.ini</c>（<c>BasedOn=GameLobbyBase.ini</c>）
        /// 的 <c>[GameOptionsPanel]</c> <c>$CC-GO*</c> 控件集合，见 <see cref="GameOptionsIniLoader"/>。
        /// 状态随 SkirmishSettings.ini [GameOptions] 节持久化，并在生成 spawn.ini 时写入 / 应用地图代码。
        /// </summary>
        public IReadOnlyList<GameSessionOption> GameOptions { get; } =
            GameOptionsIniLoader.Load(GameOptionsIniLoader.SKIRMISH_INI);

        /// <summary>设置复选框游戏选项状态（仅接受 GameOptions 中的选项；强制选项不可改）。</summary>
        public void SetCheckBoxOption(GameSessionCheckBoxOption option, bool isChecked)
        {
            if (!GameOptions.Contains(option) || IsGameOptionForced(option))
                return;
            option.Checked = isChecked;
            NotifyChanged();
        }

        /// <summary>设置下拉游戏选项选中索引（仅接受 GameOptions 中的选项，越界回退到边界值；强制选项不可改）。</summary>
        public void SetDropDownOption(GameSessionDropDownOption option, int selectedIndex)
        {
            if (!GameOptions.Contains(option) || IsGameOptionForced(option))
                return;
            option.SelectedIndex = option.Items.Count > 0 ? Math.Clamp(selectedIndex, 0, option.Items.Count - 1) : 0;
            NotifyChanged();
        }

        /// <summary>选项是否被游戏模式/地图强制（原版 LoadSettings：强制选项忽略已保存值；
        /// UI 据此禁用控件）。</summary>
        public bool IsGameOptionForced(GameSessionOption option) =>
            ForcedGameOptions.IsForced(SelectedMap, option);

        /// <summary>将当前地图 / 游戏模式的强制选项值写入选项当前值（原版 ChangeMap 的
        /// ForcedCheckBoxValues / ForcedDropDownValues 语义：换图后锁定为强制值，地图覆盖模式）。</summary>
        public void ApplyForcedGameOptions() => ForcedGameOptions.Apply(SelectedMap, GameOptions);

        /// <summary>加载遭遇战设置并生成种子；进入页面时同步当前玩家名。</summary>
        public void Initialize()
        {
            if (HumanPlayer is { } player)
            {
                player.Name = ProgramConstants.PLAYERNAME;
                return;
            }

            RandomSeed = _random.Next();
            LoadSettings();

            if (HumanPlayer is not null)
                HumanPlayer.Name = ProgramConstants.PLAYERNAME;

            AcknowledgeSetup();
            NotifyChanged();
        }

        /// <summary>比较对局配置。页面切换、地图筛选和排序不影响比较基准。</summary>
        public bool HasSetupChanges => _setupBaseline is not null && !_setupBaseline.Matches(CaptureSetup());

        /// <summary>把当前对局配置作为下次检查的基准。</summary>
        public void AcknowledgeSetup() => _setupBaseline = CaptureSetup();

        private SetupSnapshot CaptureSetup() => new(
            SelectedMap is { } map ? (map.Map.BaseFilePath, map.GameMode.Name) : null,
            HumanPlayer is { } player ? PlayerSetup.FromPlayer(player) : null,
            _aiPlayers.Select(PlayerSetup.FromPlayer).ToArray(),
            GameOptions.Select(option => option.GetPersistedValue()).ToArray(),
            UseTeamStartMappings,
            GetActiveTeamStartMappings().OrderBy(mapping => mapping.Start)
                .Select(mapping => (mapping.Start, mapping.Team)).ToArray());

        /// <summary>重新生成随机种子。原版在每次游戏进程退出后调用（<c>GameProcessExited</c>），
        /// 保证连续多局不共用同一 <c>Seed</c>（地图事件/资源分布随机性）。</summary>
        public void RegenerateSeed() => RandomSeed = _random.Next();

        /// <summary>选择地图 / 游戏模式：切换后重置人类出生点到地图允许的首个位置。</summary>
        public void ChangeMap(GameModeMap gameModeMap)
        {
            if (SelectedMap == gameModeMap)
                return;

            SelectedMap = gameModeMap;

            // 换图后出生点重置：ForceRandomStartLocations 图 → 全员随机（0）；否则人类回到允许的首个位置
            // （与 AI 可能冲突的旧值由开始前校验兜底）
            if (ForceRandomStarts)
            {
                if (HumanPlayer is not null)
                    HumanPlayer.StartingLocation = 0;
                foreach (var ai in _aiPlayers)
                    ai.StartingLocation = 0;
            }
            else if (HumanPlayer is not null)
            {
                var allowed = GetSortedAllowedStartingLocations();
                // 观战者不占用出生点（保持 0 = “???”）
                HumanPlayer.StartingLocation = IsHumanSpectator ? 0 : allowed.Count > 0 ? allowed[0] : 1;
            }

            // 原版 ChangeMap（GameLobbyBase）：非 coop 且 ForceNoTeams 地图 → 全员 TeamId=0（无队伍）
            if (!IsCoop && SelectedMap.ForceNoTeams)
            {
                if (HumanPlayer is not null)
                    HumanPlayer.TeamId = 0;
                foreach (var ai in _aiPlayers)
                    ai.TeamId = 0;
            }

            // 自动结盟依赖当前地图的 TeamStartMapping 预设：换图后重置（无预设则关闭）
            ResetTeamStartMappingsForCurrentMap();

            // 换图后自动结盟仍启用（原版 ForceNoTeams 语义）：全员队伍清零，保证映射生效
            if (ExtraOptions.IsUseTeamStartMappings)
                ResetAllPlayerTeams();

            // 换图后应用新地图 / 模式的强制游戏选项（原版 ChangeMap 的强制选项语义）
            ApplyForcedGameOptions();

            NotifyChanged();
        }

        // ── 队伍配置（G6） ──

        /// <summary>队伍是否可配置：coop 或 ForceNoTeams 地图禁用（同原版 AllowDropDown 条件）。</summary>
        public bool TeamsEnabled => !IsCoop && !(SelectedMap?.ForceNoTeams ?? false);

        /// <summary>人类玩家队伍编号（0=无，1..4=A..D）。</summary>
        public int HumanTeamId => HumanPlayer?.TeamId ?? 0;

        /// <summary>队伍编号转显示名（0→"-"，1..4→A..D）。</summary>
        public static string GetTeamName(int teamId) =>
            teamId > 0 && teamId <= ProgramConstants.TEAMS.Count
                ? ProgramConstants.TEAMS[teamId - 1]
                : "-";

        /// <summary>设置人类玩家队伍（0..4，越界回退 0；队伍禁用时忽略）。</summary>
        public void SetHumanTeam(int teamId)
        {
            if (HumanPlayer is null || !TeamsEnabled)
                return;
            HumanPlayer.TeamId = Math.Clamp(teamId, 0, ProgramConstants.TEAMS.Count);
            NotifyChanged();
        }

        /// <summary>设置指定 AI 玩家的队伍（0..4，越界回退 0；队伍禁用时忽略）。</summary>
        public void SetAITeam(PlayerInfo ai, int teamId)
        {
            if (!_aiPlayers.Contains(ai) || !TeamsEnabled)
                return;
            ai.TeamId = Math.Clamp(teamId, 0, ProgramConstants.TEAMS.Count);
            NotifyChanged();
        }

        /// <summary>全员（人类 + AI）队伍清零（原版 ForceNoTeams 语义，自动结盟启用时调用）。</summary>
        private void ResetAllPlayerTeams()
        {
            if (HumanPlayer is not null)
                HumanPlayer.TeamId = 0;
            foreach (var ai in _aiPlayers)
                ai.TeamId = 0;
        }

        // ── 自动结盟（Auto Allying，G6） ──

        /// <summary>自动结盟配置（会话级，不持久化，同原版 PlayerExtraOptions 语义）。</summary>
        public PlayerExtraOptions ExtraOptions { get; } = new();

        /// <summary>是否启用自动结盟（按出生点分配队伍）。</summary>
        public bool UseTeamStartMappings => ExtraOptions.IsUseTeamStartMappings;

        /// <summary>当前地图的 TeamStartMapping 预设（原版 ddTeamStartMappingPreset 数据源）。</summary>
        public IReadOnlyList<TeamStartMappingPreset> TeamStartMappingPresets =>
            SelectedMap?.Map.TeamStartMappingPresets ?? new List<TeamStartMappingPreset>();

        /// <summary>自动结盟是否可用：非 coop / ForceNoTeams 即可（对齐原版 UseTeamStartMappingsAllowChecking——
        /// 只要不是 coop 就允许勾选）；地图预设只影响预设下拉的内容，不决定开关能否操作。</summary>
        public bool TeamStartMappingsAllowed =>
            SelectedMap is not null
            && !SelectedMap.IsCoop
            && !SelectedMap.ForceNoTeams;

        /// <summary>地图允许的出生点（升序，1..MaxPlayers；未选图时为通用范围）。
        /// 玩家行「出生点」下拉数据源（同原版 ddStartLocation 选项）。</summary>
        public List<int> StartLocationOptions => GetSortedAllowedStartingLocations();

        /// <summary>当前地图允许编辑的自动结盟出生点集合（同原版 AllowedStartingLocations）。</summary>
        public HashSet<int> AllowedTeamStartMappingLocations
        {
            get
            {
                if (SelectedMap is null)
                    return new HashSet<int>(Enumerable.Range(1, MaxPlayersConst));
                try
                {
                    return SelectedMap.AllowedStartingLocations
                        .Where(l => l > 0)
                        .ToHashSet();
                }
                catch
                {
                    return new HashSet<int>(Enumerable.Range(1, MaxPlayersConst));
                }
            }
        }

        /// <summary>启用/禁用自动结盟；启用时用地图首个预设（或默认映射）初始化映射列表。
        /// 同原版：启用自动结盟即强制 ForceNoTeams，全员 TeamId 清零，保证 AllianceHolder 走映射分支。</summary>
        public void SetUseTeamStartMappings(bool use)
        {
            if (use && !TeamStartMappingsAllowed)
                return;

            ExtraOptions.IsUseTeamStartMappings = use;
            if (use)
            {
                ResetTeamStartMappingsForCurrentMap(forceEnable: true);
                ResetAllPlayerTeams();
            }
            else
            {
                ExtraOptions.TeamStartMappings.Clear();
            }

            NotifyChanged();
        }

        /// <summary>应用指定索引的预设映射到自动结盟列表。</summary>
        public void ApplyTeamStartMappingPreset(int presetIndex)
        {
            var presets = TeamStartMappingPresets;
            if (presetIndex < 0 || presetIndex >= presets.Count)
                return;
            ExtraOptions.TeamStartMappings = new List<TeamStartMapping>(
                presets[presetIndex].TeamStartMappings.Select(m => new TeamStartMapping
                {
                    Start = m.Start,
                    Team = m.Team
                }));
            NotifyChanged();
        }

        /// <summary>更新单个出生点的自动结盟队伍分配。</summary>
        public void SetTeamStartMapping(int start, string team)
        {
            if (!UseTeamStartMappings)
                return;
            var existing = ExtraOptions.TeamStartMappings.FirstOrDefault(m => m.Start == start);
            if (existing is not null)
                existing.Team = team;
            else
                ExtraOptions.TeamStartMappings.Add(new TeamStartMapping { Start = start, Team = team });
            NotifyChanged();
        }

        /// <summary>生效中的出生点→队伍映射（未启用自动结盟时返回空列表，spawn.ini 不写联盟兜底）。</summary>
        public List<TeamStartMapping> GetActiveTeamStartMappings() =>
            ExtraOptions.IsUseTeamStartMappings
                ? new List<TeamStartMapping>(ExtraOptions.TeamStartMappings)
                : new List<TeamStartMapping>();

        /// <summary>按当前地图重置自动结盟映射：有预设取首个，无预设取地图默认映射，仍无则清空。</summary>
        private void ResetTeamStartMappingsForCurrentMap(bool forceEnable = false)
        {
            var presets = TeamStartMappingPresets;
            if (presets.Count > 0)
            {
                ExtraOptions.TeamStartMappings = new List<TeamStartMapping>(
                    presets[0].TeamStartMappings.Select(m => new TeamStartMapping { Start = m.Start, Team = m.Team }));
            }
            else if (SelectedMap?.Map.TeamStartMappings is { } defaults && defaults.Count > 0)
            {
                ExtraOptions.TeamStartMappings = new List<TeamStartMapping>(
                    defaults.Select(m => new TeamStartMapping { Start = m.Start, Team = m.Team }));
            }
            else
            {
                ExtraOptions.TeamStartMappings = new List<TeamStartMapping>();
                if (!forceEnable)
                    ExtraOptions.IsUseTeamStartMappings = false;
            }
        }

        // ── 人类玩家配置 ──

        public void SetHumanOption(int side, int color, int start)
        {
            if (HumanPlayer is null)
                return;
            HumanPlayer.SideId = side;
            HumanPlayer.ColorId = color;
            // 观战者不占用出生点（同原版 CopyPlayerDataFromUI：SideId == 观战索引 → StartingLocation = 0）
            HumanPlayer.StartingLocation = side == SpectatorSideIndex ? 0 : start;
            NotifyChanged();
        }

        // ── AI 玩家配置 ──

        /// <summary>在指定槽位添加一个 AI 玩家（原版空槽下拉语义：选难度即占位）：
        /// 阵营/颜色默认随机（<see cref="RandomSideId"/> / <see cref="RandomColorId"/>，开局时避开已选颜色），
        /// 出生点取第一个空闲值，名称与难度联动（Easy/Medium/Hard AI）。</summary>
        public void AddAI(int slot, int level = 0)
        {
            int count = _aiPlayers.Count;
            if (slot < 0 || slot > count || count >= MaxAIPlayersConst)
                throw new InvalidOperationException(string.Format(
                    UiText.T("SkirmishSvc.TooManyAI", "You can add at most {0} AI players."), MaxAIPlayersConst));

            level = Math.Clamp(level, 0, 2);
            var ai = new PlayerInfo(GetAIName(level), RandomSideId, 0, RandomColorId, 0)
            {
                IsAI = true,
                AILevel = level,
                Index = slot
            };
            ai.StartingLocation = ForceRandomStarts ? 0 : GetFirstFreeStartingLocation();
            _aiPlayers.Insert(slot, ai);
            for (int i = 0; i < _aiPlayers.Count; i++)
                _aiPlayers[i].Index = i;
            NotifyChanged();
        }

        /// <summary>末尾追加一个默认 Easy AI（原版 InitDefaultSettings / 重置场景）。</summary>
        public void AddAI() => AddAI(_aiPlayers.Count, 0);

        /// <summary>移除指定 AI 玩家（需是列表中的 AI）。</summary>
        public void RemoveAI(PlayerInfo ai)
        {
            if (!_aiPlayers.Remove(ai))
                return;
            for (int i = 0; i < _aiPlayers.Count; i++)
                _aiPlayers[i].Index = i;
            NotifyChanged();
        }

        /// <summary>修改指定 AI 玩家的阵营 / 颜色 / 出生点。</summary>
        public void SetAIOption(PlayerInfo ai, int side, int color, int start)
        {
            if (!_aiPlayers.Contains(ai))
                return;
            ai.SideId = side;
            ai.ColorId = color;
            ai.StartingLocation = start;
            NotifyChanged();
        }

        /// <summary>设置指定 AI 玩家的难度（0=Easy / 1=Medium / 2=Hard）；名称随难度联动（同原版 AI 命名）。</summary>
        public void SetAILevel(PlayerInfo ai, int level)
        {
            if (!_aiPlayers.Contains(ai))
                return;
            ai.AILevel = Math.Clamp(level, 0, 2);
            ai.Name = GetAIName(ai.AILevel);
            NotifyChanged();
        }

        // ── 校验与开始 ──

        /// <summary>
        /// 生成写 spawn.ini 用的玩家副本：把随机阵营选项（-1 完全随机 / -2 起自定义选择器）
        /// 解析成具体阵营索引（同原版 PlayerHouseInfo.RandomizeSide；按本局随机种子，一局内固定）。
        /// 界面上的选择保持原样，不改动。
        /// </summary>
        public (PlayerInfo Human, List<PlayerInfo> AIs) CreateLaunchRoster()
        {
            var random = new Random(RandomSeed);

            int ResolveSideId(int sideId)
            {
                if (sideId >= 0)
                    return sideId; // 真实阵营索引，或观战（SideCount）

                if (sideId == RandomSideId)
                    return random.Next(0, SideCount);

                int selectorIndex = -sideId - 2;
                if (selectorIndex >= 0 && selectorIndex < RandomSelectorCount)
                {
                    int[] positions = RandomSelectors[selectorIndex].Sides
                        .Where(p => p >= 0 && p < SideCount)
                        .ToArray();
                    if (positions.Length > 0)
                        return positions[random.Next(positions.Length)];
                }

                return random.Next(0, SideCount);
            }

            // 颜色随机（同原版 GameLobbyBase.Randomize / PlayerHouseInfo.RandomizeColor：
            // 先收集全部颜色并从已明确选择的颜色中剔除，再按玩家顺序逐个随机挑选并移除）。
            var mpColors = MultiplayerColor.LoadColors();
            List<int> freeColorIndexes = Enumerable.Range(0, mpColors.Count).ToList();
            List<PlayerInfo> colorSources = _aiPlayers.ToList();
            if (HumanPlayer is not null)
                colorSources.Insert(0, HumanPlayer);
            foreach (PlayerInfo source in colorSources)
            {
                if (source.ColorId != RandomColorId)
                    freeColorIndexes.RemoveAll(i => mpColors[i].GameColorIndex == source.ColorId);
            }

            int ResolveColorId(int colorId)
            {
                if (colorId != RandomColorId)
                    return colorId;

                if (freeColorIndexes.Count == 0)
                    return mpColors.Count > 0 ? mpColors[0].GameColorIndex : 0;

                int index = random.Next(0, freeColorIndexes.Count);
                int chosen = freeColorIndexes[index];
                freeColorIndexes.RemoveAt(index);
                return mpColors[chosen].GameColorIndex;
            }

            PlayerInfo CreateResolved(PlayerInfo source) =>
                new(source.Name, ResolveSideId(source.SideId), source.StartingLocation, ResolveColorId(source.ColorId), source.TeamId)
                {
                    Ready = source.Ready,
                    AutoReady = source.AutoReady,
                    IsAI = source.IsAI,
                    IsInGame = source.IsInGame,
                    IPAddress = source.IPAddress,
                    Port = source.Port,
                    HashReceived = source.HashReceived,
                    Index = source.Index,
                    Ping = source.Ping,
                    AILevel = source.AILevel
                };

            return (CreateResolved(HumanPlayer!), _aiPlayers.Select(CreateResolved).ToList());
        }

        /// <summary>
        /// 校验对局合法性，返回错误描述（null 表示合法）。
        /// 移植原版 SkirmishLobby.CheckGameValidity：模式单机限制、最小/最大玩家数、
        /// 出生点冲突（仅 EnforceMaxPlayers 时校验，同原版）。
        /// </summary>
        public string? CheckGameValidity()
        {
            if (SelectedMap is null)
                return UiText.T("SkirmishSvc.SelectMapAndMode", "Please select a map and a game mode first.");

            var gmm = SelectedMap;
            // G5：观战者不计入玩家数（同原版 CheckGameValidity：Players 中 Spectator 阵营的玩家不计入 totalPlayerCount）
            int totalPlayerCount = (IsHumanSpectator ? 0 : 1) + _aiPlayers.Count;

            if (gmm.MultiplayerOnly)
                return string.Format(UiText.T("SkirmishSvc.MultiplayerOnly",
                    "{0} can only be played on CnCNet and LAN."), gmm);

            if (gmm.EnforceMinPlayers && totalPlayerCount < gmm.MinPlayers)
                return string.Format(UiText.T("SkirmishSvc.MinPlayersRequired",
                    "{0} requires at least {1} players."), gmm, gmm.MinPlayers);

            if (gmm.EnforceMaxPlayers)
            {
                if (totalPlayerCount > gmm.MaxPlayers)
                    return string.Format(UiText.T("SkirmishSvc.MaxPlayersExceeded",
                        "{0} supports at most {1} players."), gmm, gmm.MaxPlayers);

                IEnumerable<PlayerInfo> all = new[] { HumanPlayer! }.Concat(_aiPlayers);
                foreach (var p in all)
                {
                    if (p.StartingLocation == 0)
                        continue;
                    if (all.Count(x => x.StartingLocation == p.StartingLocation) > 1)
                        return UiText.T("SkirmishSvc.SharedStartLocation",
                            "Multiple players cannot share the same starting location.");
                }
            }

            // G5：合作任务不可观战（同原版 SkirmishLobby.CheckGameValidity）
            if (gmm.IsCoop && IsHumanSpectator)
                return UiText.T("SkirmishSvc.CoopNoSpectator",
                    "Co-op missions cannot be spectated. Please choose an actual side.");

            // 自动结盟映射校验（原版 GetTeamMappingsError：出生点映射不重复 + 至少两个队伍）
            if (UseTeamStartMappings)
            {
                string? teamMappingsError = ExtraOptions.GetTeamMappingsError();
                if (teamMappingsError is not null)
                    return teamMappingsError;
            }

            return null;
        }

        /// <summary>开始游戏：校验通过后保存设置、生成唯一 GameID 并触发启动事件。</summary>
        public void StartGame()
        {
            string? error = CheckGameValidity();
            if (error is not null)
                throw new InvalidOperationException(error);

            SaveSettings();
            AcknowledgeSetup();

            // 原版按战绩统计 + 日月时分生成 GameID；本端无战绩库，取随机正数保证唯一性
            UniqueGameId = _random.Next(1, int.MaxValue);
            GameStartRequested?.Invoke();
        }

        /// <summary>将人类 + 全部 AI 玩家合并为玩家列表（供加载页展示 / spawn.ini 生成）。</summary>
        public List<PlayerInfo> GetPlayerInfos()
        {
            var result = new List<PlayerInfo>(1 + _aiPlayers.Count);
            if (HumanPlayer is not null)
                result.Add(HumanPlayer);
            result.AddRange(_aiPlayers);
            return result;
        }

        /// <summary>地图预览上的出生点（百分比坐标 + 当前占用者），与在线/局域网房间一致。</summary>
        public List<SpawnPointState> GetSpawnPointStates()
        {
            var result = new List<SpawnPointState>();
            var map = SelectedMap?.Map;
            if (map is null)
                return result;

            List<Point> coords;
            try
            {
                coords = map.GetStartingLocationPreviewCoords(new Point(1000, 1000));
            }
            catch
            {
                return result;
            }

            int shown = Math.Min(coords.Count, MaxPlayers);
            var all = GetPlayerInfos();
            for (int i = 0; i < shown; i++)
            {
                var occupant = all.FirstOrDefault(p => p.StartingLocation == i + 1);
                result.Add(new SpawnPointState(
                    i + 1,
                    Math.Clamp(coords[i].X / 1000.0, 0.0, 1.0),
                    Math.Clamp(coords[i].Y / 1000.0, 0.0, 1.0),
                    occupant?.Name,
                    occupant?.ColorId ?? -1,
                    occupant is not null && !occupant.IsAI && occupant.Name == ProgramConstants.PLAYERNAME));
            }
            return result;
        }

        // ── 持久化（Client/SkirmishSettings.ini，格式与原版兼容） ──

        /// <summary>保存遭遇战配置：人类玩家、AI 玩家、地图与游戏模式。</summary>
        public void SaveSettings()
        {
            try
            {
                FileInfo settingsFileInfo = SafePath.GetFile(ProgramConstants.InstallPath, SETTINGS_PATH);

                // 先删除旧文件，避免残留多余 AI 玩家（同原版）
                settingsFileInfo.Delete();

                var ini = new IniFile(settingsFileInfo.FullName);

                if (HumanPlayer is not null)
                    ini.SetStringValue("Player", "Info", HumanPlayer.ToString());

                for (int i = 0; i < _aiPlayers.Count; i++)
                    ini.SetStringValue("AIPlayers", i.ToString(), _aiPlayers[i].ToString());

                ini.SetStringValue("Settings", "Map", SelectedMap?.Map.SHA1 ?? string.Empty);
                ini.SetStringValue("Settings", "GameModeMapFilter", SelectedMap?.GameMode.Name ?? string.Empty);

                // G7：游戏选项持久化（同原版 SaveSettings：SaveSkirmishGameOptions 开启时写入 [GameOptions]）
                if (ClientConfiguration.Instance.SaveSkirmishGameOptions)
                {
                    foreach (GameSessionOption option in GameOptions)
                        ini.SetStringValue("GameOptions", option.Name, option.GetPersistedValue());
                }

                ini.WriteIniFile();
            }
            catch (Exception ex)
            {
                Logger.Log("Saving skirmish settings failed! Reason: " + ex);
            }
        }

        /// <summary>加载遭遇战配置；文件不存在或损坏时回退默认配置（人类 + 1 个 Easy AI）。</summary>
        private void LoadSettings()
        {
            if (!SafePath.GetFile(ProgramConstants.InstallPath, SETTINGS_PATH).Exists)
            {
                InitDefaultSettings();
                return;
            }

            var ini = new IniFile(SafePath.CombineFilePath(ProgramConstants.InstallPath, SETTINGS_PATH));

            // 游戏模式：新格式 GameModeMapFilter / 旧格式 GameMode 回退
            string modeName = ini.GetStringValue("Settings", "GameModeMapFilter", string.Empty);
            if (string.IsNullOrEmpty(modeName))
                modeName = ini.GetStringValue("Settings", "GameMode", string.Empty);

            string mapSHA1 = ini.GetStringValue("Settings", "Map", string.Empty);
            var gmm = FindGameModeMap(modeName, mapSHA1);
            SelectedMap = gmm;

            var player = PlayerInfo.FromString(ini.GetStringValue("Player", "Info", string.Empty));
            if (player is null)
            {
                Logger.Log("Failed to load human player information from skirmish settings!");
                InitDefaultSettings();
                return;
            }

            CheckLoadedPlayerVariableBounds(player);
            player.Name = ProgramConstants.PLAYERNAME;
            HumanPlayer = player;

            List<string> keys = ini.GetSectionKeys("AIPlayers") ?? new List<string>();

            bool aiAllowed = gmm is not null && !gmm.HumanPlayersOnly;
            foreach (string key in keys)
            {
                if (!aiAllowed)
                    break;
                if (_aiPlayers.Count >= MaxAIPlayersConst)
                    break;

                var aiPlayer = PlayerInfo.FromString(ini.GetStringValue("AIPlayers", key, string.Empty));
                if (aiPlayer is null)
                {
                    Logger.Log("Failed to load AI player information from skirmish settings!");
                    InitDefaultSettings();
                    return;
                }

                CheckLoadedPlayerVariableBounds(aiPlayer, true);
                aiPlayer.IsAI = true;
                _aiPlayers.Add(aiPlayer);
            }

            // G7：加载游戏选项（同原版 LoadSettings：SaveSkirmishGameOptions 开启时读取 [GameOptions]）。
            // 被强制的选项同样读入保存值——它作为“玩家自己的选择”记入快照，随后由
            // ApplyForcedGameOptions 覆盖显示值为当前地图的强制值；换到不强制该选项的地图后恢复。
            if (ClientConfiguration.Instance.SaveSkirmishGameOptions)
            {
                foreach (GameSessionOption option in GameOptions)
                    option.SetPersistedValue(ini.GetStringValue("GameOptions", option.Name, string.Empty));
            }

            // 应用当前地图 / 模式的强制值（强制期间不影响已记入快照的用户选择）
            ApplyForcedGameOptions();
        }

        /// <summary>默认配置：人类玩家（随机阵营/随机颜色/无出生点）+ 1 个 Easy AI（同原版 InitDefaultSettings）。
        /// 注意：上游 SideId/ColorId 本身就是下拉索引（0 = Random），本类改用负数表示随机
        /// （<see cref="RandomSideId"/> / <see cref="RandomColorId"/>），故默认值不能再沿用上游的 0，
        /// 否则会落到第一个真实阵营/第一个颜色（黄色），且人类与 AI 同色。</summary>
        private void InitDefaultSettings()
        {
            HumanPlayer = new PlayerInfo(ProgramConstants.PLAYERNAME, RandomSideId, 0, RandomColorId, 0);

            _aiPlayers.Clear();
            var aiPlayer = new PlayerInfo(GetAIName(0), RandomSideId, 0, RandomColorId, 0)
            {
                IsAI = true,
                AILevel = 0,
                Index = 0
            };
            _aiPlayers.Add(aiPlayer);

            SelectedMap = _mapLoader.GameModeMaps.FirstOrDefault();
            ApplyForcedGameOptions();
        }

        // ── 工具方法 ──

        /// <summary>校验加载的玩家字段不越界（阵营/颜色/出生点），越界回退默认值（同原版）。
        /// G5：人类允许阵营索引 == SideCount（观战 Spectator）；AI 减去观战索引（sideCount--，不可观战）。
        /// 随机阵营标识为负数（-1 完全随机、-2 起为随机选择器），下限为 -(选择器数量 + 1)。</summary>
        private void CheckLoadedPlayerVariableBounds(PlayerInfo pInfo, bool isAIPlayer = false)
        {
            int sideCount = SideCount;
            if (isAIPlayer)
                sideCount--;

            int minSide = -(RandomSelectorCount + 1);
            if (pInfo.SideId < minSide || pInfo.SideId > sideCount)
                pInfo.SideId = 0;

            if (pInfo.ColorId < RandomColorId || pInfo.ColorId >= MultiplayerColor.LoadColors().Count)
                pInfo.ColorId = 0;

            if (pInfo.StartingLocation < 0 || pInfo.StartingLocation > MaxPlayersConst
                || (SelectedMap?.ForceRandomStartLocations ?? false))
            {
                pInfo.StartingLocation = 0;
            }

            // 兼容旧存档：观战者不应占用出生点
            if (!isAIPlayer && pInfo.SideId == SideCount)
                pInfo.StartingLocation = 0;
        }

        /// <summary>按地图/模式允许的出生点（升序）生成当前可用的完整出生点列表。</summary>
        private List<int> GetSortedAllowedStartingLocations()
        {
            if (SelectedMap is null)
                return Enumerable.Range(1, MaxPlayersConst).ToList();
            try
            {
                return SelectedMap.AllowedStartingLocations
                    .Where(l => l > 0)
                    .OrderBy(l => l)
                    .ToList();
            }
            catch
            {
                return Enumerable.Range(1, MaxPlayersConst).ToList();
            }
        }

        /// <summary>返回当前未被任何玩家占用的最小出生点（用于新增 AI 的默认出生点）。</summary>
        private int GetFirstFreeStartingLocation()
        {
            var occupied = GetPlayerInfos().Select(p => p.StartingLocation).ToHashSet();
            foreach (int loc in GetSortedAllowedStartingLocations())
            {
                if (!occupied.Contains(loc))
                    return loc;
            }
            return 0;
        }

        /// <summary>按游戏模式名 + 地图 SHA1 在 MapLoader 全量集合中查找 GameModeMap。</summary>
        private GameModeMap? FindGameModeMap(string modeName, string mapSHA1)
        {
            if (string.IsNullOrEmpty(modeName) && string.IsNullOrEmpty(mapSHA1))
                return _mapLoader.GameModeMaps.FirstOrDefault();

            return _mapLoader.GameModeMaps.FirstOrDefault(g =>
                (string.IsNullOrEmpty(modeName)
                    || string.Equals(g.GameMode.Name, modeName, StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrEmpty(mapSHA1)
                    || string.Equals(g.Map.SHA1, mapSHA1, StringComparison.OrdinalIgnoreCase)))
                ?? _mapLoader.GameModeMaps.FirstOrDefault(g =>
                    string.IsNullOrEmpty(modeName)
                    || string.Equals(g.GameMode.Name, modeName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>清除当前地图选择（删除自定义地图且其为当前选中图时调用，同原版删除后重选语义）。</summary>
        public void ClearSelectedMap()
        {
            SelectedMap = null;
            NotifyChanged();
        }

        /// <summary>游戏选项预设载入后通知 UI 刷新（同原版 LoadGameOptionPreset 后的变更通知）。
        /// 预设不得覆盖强制选项：先重新应用当前地图 / 模式的强制值。</summary>
        public void NotifyGameOptionsChanged()
        {
            ApplyForcedGameOptions();
            NotifyChanged();
        }

        /// <summary>按 AI 序号取默认名称（AI 难度命名，与原版一致）。</summary>
        private static string GetAIName(int index) =>
            index >= 0 && index < ProgramConstants.AI_PLAYER_NAMES.Count
                ? ProgramConstants.AI_PLAYER_NAMES[index]
                : $"AI {index + 1}";

        private void NotifyChanged() => Changed?.Invoke();
    }
}
