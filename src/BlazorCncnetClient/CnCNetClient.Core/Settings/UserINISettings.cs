using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using CnCNetClient.Core.Enums;
using CnCNetClient.Core.Extensions;
using CnCNetClient.Core.Settings;

using CnCNetClient.Tools;

namespace CnCNetClient.Core
{
    public class UserINISettings
    {
        private static UserINISettings _instance;

        public const string VIDEO = "Video";
        public const string MULTIPLAYER = "MultiPlayer";
        public const string OPTIONS = "Options";
        public const string AUDIO = "Audio";
        public const string COMPATIBILITY = "Compatibility";
        public const string GAME_FILTERS = "GameFilters";
        public const string GAME_OPTION_FILTERS = "GameOptionFilters";
        private const string FAVORITE_MAPS = "FavoriteMaps";
        private const string REPLAYS = "Replays";

        private const bool DEFAULT_SHOW_FRIENDS_ONLY_GAMES = false;
        private const bool DEFAULT_HIDE_LOCKED_GAMES = false;
        private const bool DEFAULT_HIDE_PASSWORDED_GAMES = false;
        private const bool DEFAULT_HIDE_INCOMPATIBLE_GAMES = false;
        private const int DEFAULT_MAX_PLAYER_COUNT = 8;

        // 游戏侧分辨率默认值：首次启动（游戏 INI 无分辨率键）时按客户端窗口下限 1280x720 建屏，
        // 而非游戏的 1024x768，避免「首次进入比客户端窗口小、设置里选过才变大」。
        private const int DEFAULT_INGAME_WIDTH = 1280;
        private const int DEFAULT_INGAME_HEIGHT = 720;

        public static UserINISettings Instance
        {
            get
            {
                if (_instance == null)
                    throw new InvalidOperationException("UserINISettings not initialized!");

                return _instance;
            }
        }

        /// <summary>
        /// 兼容入口：客户端设置取自安装根、游戏设置取自游戏内容根（旧布局下两者相同）。
        /// </summary>
        public static void Initialize(string userIniFileName)
        {
            Initialize(
                SafePath.CombineFilePath(ProgramConstants.InstallPath, userIniFileName),
                SafePath.CombineFilePath(ProgramConstants.GamePath, GetGameSettingsIniName(userIniFileName)),
                userIniFileName);
        }

        /// <summary>
        /// 初始化用户设置（三根模型，docs/game-dir-layout-plan.md §5.3）：
        /// <paramref name="clientSettingsPath"/> 为客户端专有设置（<c>InstallPath\ClientSettings.ini</c>），
        /// <paramref name="gameSettingsPath"/> 为游戏自身 INI（<c>GamePath\RA2MD.ini</c>）。
        /// </summary>
        public static void Initialize(string clientSettingsPath, string gameSettingsPath, string userIniFileName)
        {
            if (_instance != null)
                throw new InvalidOperationException("UserINISettings has already been initialized!");

            var userIni = new IniFile(clientSettingsPath);

            // 游戏侧参数（分辨率/音量/滚屏/速度/难度）以游戏自身 INI 为准（YR 即 RA2MD.ini，
            // 也是 gamemd 实际读取的文件），与官方 CnCNet 客户端共用，避免双方各存一份互相覆盖。
            var gameIni = new IniFile(gameSettingsPath);

            string userDefaultIniFilePath = SafePath.CombineFilePath(ProgramConstants.GetResourcePath(), "UserDefaults.ini");

            if (!File.Exists(userDefaultIniFilePath))
            {
                _instance = new UserINISettings(userIni, gameIni);
                MigrateGameSettingsToGameIni(userIni, gameIni);
                return;
            }

            var userDefaultIni = new IniFile(userDefaultIniFilePath);

            var combinedUserIni = userDefaultIni.Clone();
            combinedUserIni.FileName = null;

            // Combine userIni and userDefaultIni
            foreach (string sectionName in userIni.GetSections())
            {
                IniSection userSection = userIni.GetSection(sectionName);

                IniSection combinedUserSection = combinedUserIni.GetSection(sectionName);
                if (combinedUserSection == null)
                {
                    combinedUserSection = new IniSection(sectionName);
                    combinedUserIni.AddSection(combinedUserSection);
                }

                foreach ((var key, var value) in userSection.Keys)
                {
                    combinedUserSection.AddOrReplaceKey(key, value);
                }
            }

            combinedUserIni.FileName = userIni.FileName;

            _instance = new UserINISettings(combinedUserIni, gameIni);
            MigrateGameSettingsToGameIni(userIni, gameIni);
        }

        /// <summary>
        /// 游戏自身 INI 的文件名（ClientDefinitions [Settings] SettingsFile；YR/TS 为 RA2MD.ini，
        /// 也就是 gamemd 实际读取的配置文件）。未配置时退回客户端设置文件名。
        /// </summary>
        private static string GetGameSettingsIniName(string userIniFileName)
        {
            string name = ClientConfiguration.Instance.SettingsIniName;

            return string.IsNullOrWhiteSpace(name) ? userIniFileName : name;
        }

        /// <summary>
        /// 游戏侧参数（分辨率/音量/滚屏/速度/难度）归属的键。
        /// 这些键以游戏 INI 为准，客户端设置 INI 只保留客户端专有项。
        /// </summary>
        private static IEnumerable<(string Section, string Key)> GameOwnedSettingKeys()
        {
            bool isRA = ClientConfiguration.Instance.ClientGameType == ClientType.RA;
            bool isTS = ClientConfiguration.Instance.ClientGameType == ClientType.TS;

            yield return isRA ? (OPTIONS, "Width") : (VIDEO, "ScreenWidth");
            yield return isRA ? (OPTIONS, "Height") : (VIDEO, "ScreenHeight");
            yield return isTS ? (VIDEO, "UseGraphicsPatch") : (VIDEO, "VideoBackBuffer");
            yield return isRA ? (OPTIONS, "Volume") : (AUDIO, "SoundVolume");
            yield return (AUDIO, "VoiceVolume");
            yield return isRA ? (OPTIONS, "ScoreVolume") : (AUDIO, "ScoreVolume");
            yield return (AUDIO, "IsScoreShuffle");
            yield return (OPTIONS, "ScrollRate");
            yield return (OPTIONS, "DetailLevel");
            yield return (OPTIONS, "GameSpeed");
            yield return (OPTIONS, "Difficulty");
        }

        /// <summary>
        /// 一次性迁移：旧版本把这些游戏侧参数存在客户端设置 INI 里，
        /// 游戏 INI 缺对应键时按旧值补齐，避免升级后设置「看似丢失」。
        /// </summary>
        private static void MigrateGameSettingsToGameIni(IniFile userIni, IniFile gameIni)
        {
            if (ReferenceEquals(userIni, gameIni) ||
                string.Equals(userIni.FileName, gameIni.FileName, StringComparison.OrdinalIgnoreCase))
                return;

            bool changed = false;

            foreach ((string section, string key) in GameOwnedSettingKeys())
            {
                if (gameIni.KeyExists(section, key))
                    continue;

                string value = userIni.GetStringValue(section, key, string.Empty);
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                gameIni.SetStringValue(section, key, value);
                changed = true;
            }

            if (changed)
                gameIni.WriteIniFile();
        }

        protected UserINISettings(IniFile iniFile, IniFile gameSettingsIni = null)
        {
            SettingsIni = iniFile;

            // 游戏侧参数读写游戏自身 INI，客户端专有项仍留在 settings INI。
            IniFile gameIni = gameSettingsIni ?? iniFile;
            GameSettingsIni = gameIni;

            if (ClientConfiguration.Instance.ClientGameType == ClientType.TS)
                BackBufferInVRAM = new BoolSetting(gameIni, VIDEO, "UseGraphicsPatch", true);
            else
                BackBufferInVRAM = new BoolSetting(gameIni, VIDEO, "VideoBackBuffer", false);

            IngameScreenWidth = new IntSetting(
                gameIni,
                ClientConfiguration.Instance.ClientGameType == ClientType.RA ? OPTIONS : VIDEO,
                ClientConfiguration.Instance.ClientGameType == ClientType.RA ? "Width" : "ScreenWidth",
                DEFAULT_INGAME_WIDTH);

            IngameScreenHeight = new IntSetting(
                gameIni,
                ClientConfiguration.Instance.ClientGameType == ClientType.RA ? OPTIONS : VIDEO,
                ClientConfiguration.Instance.ClientGameType == ClientType.RA ? "Height" : "ScreenHeight",
                DEFAULT_INGAME_HEIGHT);

            ClientTheme = new StringSetting(iniFile, MULTIPLAYER, "Theme", ClientConfiguration.Instance.GetThemeInfoFromIndex(0).Name);
            // M4.2 移植适配：默认 UI 语言中文优先（zh-CN），非中文系统按原逻辑跟随系统翻译目录
            Translation = new StringSetting(iniFile, OPTIONS, "Translation", I18N.Translation.GetDefaultUiLocaleCode());
            TranslationGameFilesVersion = new StringSetting(iniFile, OPTIONS, nameof(TranslationGameFilesVersion), string.Empty);

            DetailLevel = new IntSetting(gameIni, OPTIONS, "DetailLevel", 2);
            Renderer = new StringSetting(iniFile, COMPATIBILITY, "Renderer", string.Empty);
            WindowedMode = new BoolSetting(iniFile, VIDEO, ClientConfiguration.Instance.WindowedModeKey, false);
            BorderlessWindowedMode = new BoolSetting(iniFile, VIDEO, "NoWindowFrame", false);
            BorderlessWindowedClient = new BoolSetting(iniFile, VIDEO, "BorderlessWindowedClient", ClientConfiguration.Instance.UserDefault_BorderlessWindowedClient);
            IntegerScaledClient = new BoolSetting(iniFile, VIDEO, "IntegerScaledClient", ClientConfiguration.Instance.UserDefault_IntegerScaledClient);
            ClientFPS = new IntSetting(iniFile, VIDEO, "ClientFPS", 60);
            // M 设置对齐旧客户端：客户端窗口分辨率独立于游戏分辨率（原版 Startup.cs 动态创建，
            // 默认取桌面推荐分辨率；移植版固定下限 1280x720 与窗口最小尺寸一致）
            ClientResolutionX = new IntSetting(iniFile, VIDEO, "ClientResolutionX", 1280);
            ClientResolutionY = new IntSetting(iniFile, VIDEO, "ClientResolutionY", 720);
            // 窗口位置（上次退出时的左上角坐标，由 WindowPlacement 保存、Program 启动时还原）
            WindowX = new IntSetting(iniFile, VIDEO, "WindowX", 100);
            WindowY = new IntSetting(iniFile, VIDEO, "WindowY", 100);
            DisplayToggleableExtraTextures = new BoolSetting(iniFile, VIDEO, "DisplayToggleableExtraTextures", true);

            // RA1 reads MultiplayerScoreVolume instead of ScoreVolume. This value is handled when saving
            ScoreVolume = new DoubleSetting(gameIni,
                ClientConfiguration.Instance.ClientGameType == ClientType.RA ? OPTIONS : AUDIO,
                "ScoreVolume",
                0.7);

            SoundVolume = new DoubleSetting(gameIni,
                ClientConfiguration.Instance.ClientGameType == ClientType.RA ? OPTIONS : AUDIO,
                ClientConfiguration.Instance.ClientGameType == ClientType.RA ? "Volume" : "SoundVolume",
                0.7);

            VoiceVolume = new DoubleSetting(gameIni, AUDIO, "VoiceVolume", 0.7);
            IsScoreShuffle = new BoolSetting(gameIni, AUDIO, "IsScoreShuffle", true);
            ClientVolume = new DoubleSetting(iniFile, AUDIO, "ClientVolume", 1.0);
            ButtonHoverVolume = new IntRangeSetting(iniFile, AUDIO, "ButtonHoverVolume", 30, 0, 100);
            PlayMainMenuMusic = new BoolSetting(iniFile, AUDIO, "PlayMainMenuMusic", true);
            StopMusicOnMenu = new BoolSetting(iniFile, AUDIO, "StopMusicOnMenu", true);
            StopGameLobbyMessageAudio = new BoolSetting(iniFile, AUDIO, "StopGameLobbyMessageAudio", true);
            MessageSound = new BoolSetting(iniFile, AUDIO, "ChatMessageSound", true);

            ScrollRate = new IntSetting(gameIni, OPTIONS, "ScrollRate", 3);
            DragDistance = new IntSetting(iniFile, OPTIONS, "DragDistance", 4);
            CustomDragDistance = new IntSetting(iniFile, OPTIONS, "CustomDragDistance", 0);
            DoubleTapInterval = new IntSetting(iniFile, OPTIONS, "DoubleTapInterval", 30);
            Win8CompatMode = new StringSetting(iniFile, OPTIONS, "Win8Compat", "No");

            PlayerName = new StringSetting(iniFile, MULTIPLAYER, "Handle", string.Empty);

            ChatColor = new IntSetting(iniFile, MULTIPLAYER, "ChatColor", -1);
            LANChatColor = new IntSetting(iniFile, MULTIPLAYER, "LANChatColor", -1);
            PingUnofficialCnCNetTunnels = new BoolSetting(iniFile, MULTIPLAYER, "PingCustomTunnels", true);
            WritePathToRegistry = new BoolSetting(iniFile, OPTIONS, "WriteInstallationPathToRegistry", ClientConfiguration.Instance.UserDefault_WriteInstallationPathToRegistry);
            PlaySoundOnGameHosted = new BoolSetting(iniFile, MULTIPLAYER, "PlaySoundOnGameHosted", true);
            SkipConnectDialog = new BoolSetting(iniFile, MULTIPLAYER, "SkipConnectDialog", false);
            PersistentMode = new BoolSetting(iniFile, MULTIPLAYER, "PersistentMode", false);
            AutomaticCnCNetLogin = new BoolSetting(iniFile, MULTIPLAYER, "AutomaticCnCNetLogin", false);
            DiscordIntegration = new BoolSetting(iniFile, MULTIPLAYER, "DiscordIntegration", true);
            SteamIntegration = new BoolSetting(iniFile, MULTIPLAYER, "SteamIntegration", true);
            AllowGameInvitesFromFriendsOnly = new BoolSetting(iniFile, MULTIPLAYER, "AllowGameInvitesFromFriendsOnly", false);
            NotifyOnUserListChange = new BoolSetting(iniFile, MULTIPLAYER, "NotifyOnUserListChange", true);
            DisablePrivateMessagePopups = new BoolSetting(iniFile, MULTIPLAYER, "DisablePrivateMessagePopups", false);
            DisableMainMenuHotkeys = new BoolSetting(iniFile, MULTIPLAYER, "DisableMainMenuHotkeys", true);
            AllowPrivateMessagesFromState = new IntSetting(iniFile, MULTIPLAYER, "AllowPrivateMessagesFromState", (int)AllowPrivateMessagesFromEnum.All);
            EnableMapSharing = new BoolSetting(iniFile, MULTIPLAYER, "EnableMapSharing", true);
            AlwaysDisplayTunnelList = new BoolSetting(iniFile, MULTIPLAYER, "AlwaysDisplayTunnelList", false);
            MapSortState = new IntSetting(iniFile, MULTIPLAYER, "MapSortState", (int)SortDirection.None);
            SearchAllGameModes = new BoolSetting(iniFile, MULTIPLAYER, "SearchAllGameModes", false);

            CheckForUpdates = new BoolSetting(iniFile, OPTIONS, "CheckforUpdates", true);

            PrivacyPolicyAccepted = new BoolSetting(iniFile, OPTIONS, "PrivacyPolicyAccepted", false);
            IsFirstRun = new BoolSetting(iniFile, OPTIONS, "IsFirstRun", true);
            CustomComponentsDenied = new BoolSetting(iniFile, OPTIONS, "CustomComponentsDenied", false);
            Difficulty = new IntSetting(gameIni, OPTIONS, "Difficulty", 1);
            ScrollDelay = new IntSetting(iniFile, OPTIONS, "ScrollDelay", 4);
            GameSpeed = new IntSetting(gameIni, OPTIONS, "GameSpeed", 1);
            ForceLowestDetailLevel = new BoolSetting(iniFile, VIDEO, "ForceLowestDetailLevel", false);
            MinimizeWindowsOnGameStart = new BoolSetting(iniFile, OPTIONS, "MinimizeWindowsOnGameStart", true);
            AutoRemoveUnderscoresFromName = new BoolSetting(iniFile, OPTIONS, "AutoRemoveUnderscoresFromName", true);
            GenerateTranslationStub = new BoolSetting(iniFile, OPTIONS, nameof(GenerateTranslationStub), false);
            GenerateOnlyNewValuesInTranslationStub = new BoolSetting(iniFile, OPTIONS, nameof(GenerateOnlyNewValuesInTranslationStub), false);

            SortState = new IntSetting(iniFile, GAME_FILTERS, "SortState", (int)SortDirection.None);
            ShowFriendGamesOnly = new BoolSetting(iniFile, GAME_FILTERS, "ShowFriendGamesOnly", DEFAULT_SHOW_FRIENDS_ONLY_GAMES);
            HideLockedGames = new BoolSetting(iniFile, GAME_FILTERS, "HideLockedGames", DEFAULT_HIDE_LOCKED_GAMES);
            HidePasswordedGames = new BoolSetting(iniFile, GAME_FILTERS, "HidePasswordedGames", DEFAULT_HIDE_PASSWORDED_GAMES);
            HideIncompatibleGames = new BoolSetting(iniFile, GAME_FILTERS, "HideIncompatibleGames", DEFAULT_HIDE_INCOMPATIBLE_GAMES);
            MaxPlayerCount = new IntRangeSetting(iniFile, GAME_FILTERS, "MaxPlayerCount", DEFAULT_MAX_PLAYER_COUNT, 2, 8);

            RecordReplays = new BoolSetting(iniFile, REPLAYS, "RecordReplays", true);
            MaxKeptReplays = new IntSetting(iniFile, REPLAYS, "MaxKeptReplays", 50);
            MaxReplayFolderSizeMB = new IntSetting(iniFile, REPLAYS, "MaxReplayFolderSizeMB", 2048);
            ReplayKeyframeStorageLimitMB = new IntSetting(iniFile, REPLAYS, "ReplayKeyframeStorageLimitMB", 512);
            ReplayPlaybackShroudEnabled = new BoolSetting(iniFile, REPLAYS, "PlaybackShroudEnabled", false);
            ReplayPlaybackFollowCamera = new BoolSetting(iniFile, REPLAYS, "PlaybackFollowCamera", true);
            ReplayPlaybackShowSelections = new BoolSetting(iniFile, REPLAYS, "PlaybackShowSelections", true);
            ReplayPlaybackSpectator = new BoolSetting(iniFile, REPLAYS, "PlaybackSpectator", true);
            ReplayPlaybackShowChatAndBeacons = new BoolSetting(iniFile, REPLAYS, "PlaybackShowChatAndBeacons", true);
            ReplayPlaybackGameSpeed = new IntSetting(iniFile, REPLAYS, "PlaybackGameSpeed", 0);
            ReplayPlaybackKeyframeInterval = new IntSetting(iniFile, REPLAYS, "PlaybackKeyframeInterval", 750);

            LoadFavoriteMaps(iniFile);
        }

        public IniFile SettingsIni { get; private set; }

        /// <summary>
        /// 游戏自身 INI（YR/TS 为 RA2MD.ini）：分辨率/音量/滚屏/游戏速度/难度等游戏侧参数读写此文件。
        /// 与官方 CnCNet 客户端共用，单一数据源。
        /// </summary>
        public IniFile GameSettingsIni { get; private set; }

        public event EventHandler SettingsSaved;

        /*********/
        /* VIDEO */
        /*********/

        public IntSetting IngameScreenWidth { get; private set; }
        public IntSetting IngameScreenHeight { get; private set; }

        public StringSetting ClientTheme { get; private set; }
        public string ThemeFolderPath => ClientConfiguration.Instance.GetThemePath(ClientTheme);
        public StringSetting Translation { get; private set; }
        public StringSetting TranslationGameFilesVersion { get; private set; }
        public string TranslationFolderPath => SafePath.CombineDirectoryPath(
            ClientConfiguration.Instance.TranslationsFolderPath, Translation);
        public string TranslationThemeFolderPath => SafePath.CombineDirectoryPath(
            ClientConfiguration.Instance.TranslationsFolderPath, Translation,
            ClientConfiguration.Instance.GetThemePath(ClientTheme));
        public IntSetting DetailLevel { get; private set; }
        public StringSetting Renderer { get; private set; }
        public BoolSetting WindowedMode { get; private set; }
        public BoolSetting BorderlessWindowedMode { get; private set; }
        public BoolSetting BackBufferInVRAM { get; private set; }
        public IntSetting ClientResolutionX { get; set; }
        public IntSetting ClientResolutionY { get; set; }
        public IntSetting WindowX { get; private set; }
        public IntSetting WindowY { get; private set; }
        public BoolSetting BorderlessWindowedClient { get; private set; }
        public BoolSetting IntegerScaledClient { get; private set; }
        public IntSetting ClientFPS { get; private set; }
        public BoolSetting DisplayToggleableExtraTextures { get; private set; }

        /*********/
        /* AUDIO */
        /*********/

        public DoubleSetting ScoreVolume { get; private set; }
        public DoubleSetting SoundVolume { get; private set; }
        public DoubleSetting VoiceVolume { get; private set; }
        public BoolSetting IsScoreShuffle { get; private set; }
        public DoubleSetting ClientVolume { get; private set; }
        public IntRangeSetting ButtonHoverVolume { get; private set; }
        public BoolSetting PlayMainMenuMusic { get; private set; }
        public BoolSetting StopMusicOnMenu { get; private set; }
        public BoolSetting StopGameLobbyMessageAudio { get; private set; }
        public BoolSetting MessageSound { get; private set; }

        /********/
        /* GAME */
        /********/

        public IntSetting ScrollRate { get; private set; }
        public IntSetting DragDistance { get; private set; }
        // When > 0, overrides the auto-scaled DragDistance. Allows players to set a fixed pixel threshold regardless of resolution.
        public IntSetting CustomDragDistance { get; private set; }
        public IntSetting DoubleTapInterval { get; private set; }
        public StringSetting Win8CompatMode { get; private set; }

        /************************/
        /* MULTIPLAYER (CnCNet) */
        /************************/

        public StringSetting PlayerName { get; private set; }

        public IntSetting ChatColor { get; private set; }
        public IntSetting LANChatColor { get; private set; }
        public BoolSetting PingUnofficialCnCNetTunnels { get; private set; }
        public BoolSetting WritePathToRegistry { get; private set; }
        public BoolSetting PlaySoundOnGameHosted { get; private set; }

        public BoolSetting SkipConnectDialog { get; private set; }
        public BoolSetting PersistentMode { get; private set; }
        public BoolSetting AutomaticCnCNetLogin { get; private set; }
        public BoolSetting DiscordIntegration { get; private set; }
        public BoolSetting SteamIntegration { get; private set; }
        public BoolSetting AllowGameInvitesFromFriendsOnly { get; private set; }

        public BoolSetting NotifyOnUserListChange { get; private set; }

        public BoolSetting DisablePrivateMessagePopups { get; private set; }

        public BoolSetting DisableMainMenuHotkeys { get; private set; }

        public IntSetting AllowPrivateMessagesFromState { get; private set; }

        public BoolSetting EnableMapSharing { get; private set; }

        public BoolSetting AlwaysDisplayTunnelList { get; private set; }

        public IntSetting MapSortState { get; private set; }

        public BoolSetting SearchAllGameModes { get; private set; }

        /// <summary>是否录制对局到复盘文件（旧版 UserINISettings.RecordReplays，[Replays] 节）。</summary>
        public BoolSetting RecordReplays { get; private set; }

        /// <summary>最多保留的复盘文件数量（0 = 不限制）。</summary>
        public IntSetting MaxKeptReplays { get; private set; }

        /// <summary>复盘目录容量上限（MB，0 = 不限制）。</summary>
        public IntSetting MaxReplayFolderSizeMB { get; private set; }

        /// <summary>回放关键帧存储上限（MB）。</summary>
        public IntSetting ReplayKeyframeStorageLimitMB { get; private set; }

        public BoolSetting ReplayPlaybackShroudEnabled { get; private set; }

        public BoolSetting ReplayPlaybackFollowCamera { get; private set; }

        public BoolSetting ReplayPlaybackShowSelections { get; private set; }

        public BoolSetting ReplayPlaybackSpectator { get; private set; }

        public BoolSetting ReplayPlaybackShowChatAndBeacons { get; private set; }

        /// <summary>回放默认速度（0 = 正常速度）。</summary>
        public IntSetting ReplayPlaybackGameSpeed { get; private set; }

        /// <summary>回放关键帧间隔（帧）。</summary>
        public IntSetting ReplayPlaybackKeyframeInterval { get; private set; }

        /*********************/
        /* GAME LIST FILTERS */
        /*********************/

        public IntSetting SortState { get; private set; }

        public BoolSetting ShowFriendGamesOnly { get; private set; }

        public BoolSetting HideLockedGames { get; private set; }

        public BoolSetting HidePasswordedGames { get; private set; }

        public BoolSetting HideIncompatibleGames { get; private set; }

        public IntRangeSetting MaxPlayerCount { get; private set; }

        /************************/
        /* GAME OPTION FILTERS */
        /************************/

        /// <summary>
        /// Gets the filter value for a game option (checkbox or dropdown).
        /// Returns null for "All" (no filter), or the selected index.
        /// For checkboxes: 0 = Off, 1 = On.
        /// For dropdowns: 0+ = actual option index.
        /// </summary>
        public int? GetGameOptionFilterValue(string optionName)
        {
            var section = SettingsIni.GetSection(GAME_OPTION_FILTERS);
            if (section == null || !section.KeyExists(optionName))
                return null;

            return section.GetIntValue(optionName, 0);
        }

        /// <summary>
        /// Sets the filter value for a game option.
        /// null = "All" (no filter), or the selected index.
        /// When null, removes the key from INI. Otherwise stores the index value.
        /// For checkboxes: 0 = Off, 1 = On.
        /// For dropdowns: 0+ = actual option index.
        /// </summary>
        public void SetGameOptionFilterValue(string optionName, int? value)
        {
            if (value == null)
                SettingsIni.GetSection(GAME_OPTION_FILTERS)?.RemoveKey(optionName);
            else
                SettingsIni.SetIntValue(GAME_OPTION_FILTERS, optionName, value.Value);
        }

        /********/
        /* MISC */
        /********/

        public BoolSetting CheckForUpdates { get; private set; }

        public BoolSetting PrivacyPolicyAccepted { get; private set; }
        public BoolSetting IsFirstRun { get; private set; }
        public BoolSetting CustomComponentsDenied { get; private set; }

        public IntSetting Difficulty { get; private set; }

        public IntSetting GameSpeed { get; private set; }

        public IntSetting ScrollDelay { get; private set; }

        public BoolSetting ForceLowestDetailLevel { get; private set; }

        public BoolSetting MinimizeWindowsOnGameStart { get; private set; }

        public BoolSetting AutoRemoveUnderscoresFromName { get; private set; }

        public BoolSetting GenerateTranslationStub { get; private set; }

        public BoolSetting GenerateOnlyNewValuesInTranslationStub { get; private set; }

        public List<string> FavoriteMaps { get; private set; }

        public void SetValue(string section, string key, string value)
               => SettingsIni.SetStringValue(section, key, value);

        public void SetValue(string section, string key, bool value)
            => SettingsIni.SetBooleanValue(section, key, value);

        public void SetValue(string section, string key, int value)
            => SettingsIni.SetIntValue(section, key, value);

        public string GetValue(string section, string key, string defaultValue)
            => SettingsIni.GetStringValue(section, key, defaultValue);

        public bool GetValue(string section, string key, bool defaultValue)
            => SettingsIni.GetBooleanValue(section, key, defaultValue);

        public int GetValue(string section, string key, int defaultValue)
            => SettingsIni.GetIntValue(section, key, defaultValue);

        public bool IsGameFollowed(string gameName)
            => SettingsIni.GetBooleanValue("Channels", gameName, false);

        public bool ToggleFavoriteMap(string mapSHA1, string gameModeName, bool isFavorite)
        {
            if (string.IsNullOrEmpty(mapSHA1))
                return isFavorite;

            string favoriteMapKey = FavoriteMapKey(mapSHA1, gameModeName);

            bool isCurrentlyFavorite = FavoriteMaps.Contains(favoriteMapKey);
            if (isCurrentlyFavorite)
                FavoriteMaps.Remove(favoriteMapKey);
            else
                FavoriteMaps.Add(favoriteMapKey);

            Instance.SaveSettings();

            WriteFavoriteMaps();

            return !isCurrentlyFavorite;
        }

        private void LoadFavoriteMaps(IniFile iniFile)
        {
            FavoriteMaps = new List<string>();
            bool legacyMapsLoaded = LoadLegacyFavoriteMaps(iniFile);
            var favoriteMapsSection = SettingsIni.GetOrAddSection(FAVORITE_MAPS);
            foreach (KeyValuePair<string, string> keyValuePair in favoriteMapsSection.Keys)
                FavoriteMaps.Add(keyValuePair.Value);

            if (legacyMapsLoaded)
                WriteFavoriteMaps();
        }

        public void WriteFavoriteMaps()
        {
            var favoriteMapsSection = SettingsIni.GetOrAddSection(FAVORITE_MAPS);
            favoriteMapsSection.RemoveAllKeys();
            for (int i = 0; i < FavoriteMaps.Count; i++)
                favoriteMapsSection.AddKey(i.ToString(), FavoriteMaps[i]);

            SaveSettings();
        }

        /// <summary>
        /// Checks if a specified map name and game mode name belongs to the favorite map list.
        /// Name-based favorites are migrated to SHA1.
        /// </summary>
        /// <param name="mapSHA1">The SHA1 hash of the map.</param>
        /// <param name="mapName">The name of the map.</param>
        /// <param name="gameModeName">The name of the game mode.</param>
        public bool IsFavoriteMap(string mapSHA1, string mapName, string gameModeName)
        {
            // SHA1-based lookup first
            if (!string.IsNullOrEmpty(mapSHA1) && FavoriteMaps.Contains(FavoriteMapKey(mapSHA1, gameModeName)))
                return true;

            // Fallback to name-based
            string nameKey = FavoriteMapKey(mapName, gameModeName);
            if (FavoriteMaps.Contains(nameKey))
            {
                // Migrate to SHA1
                if (!string.IsNullOrEmpty(mapSHA1))
                {
                    string sha1Key = FavoriteMapKey(mapSHA1, gameModeName);
                    if (!FavoriteMaps.Contains(sha1Key))
                    {
                        FavoriteMaps.Add(sha1Key);
                        WriteFavoriteMaps();
                    }
                    // Note: We don't remove the name-based entry here to allow other maps
                    // with the same name to also migrate. The name-based entry will be
                    // cleaned up when all maps with that name have been processed.
                }
                return true;
            }

            return false;
        }

        private string FavoriteMapKey(string identifier, string gameModeName) => $"{identifier}:{gameModeName}";

        public void ReloadSettings()
        {
            SettingsIni.Reload();

            if (!ReferenceEquals(GameSettingsIni, SettingsIni))
                GameSettingsIni.Reload();
        }

        public void ApplyDefaults()
        {
            ForceLowestDetailLevel.SetDefaultIfNonexistent();
            DoubleTapInterval.SetDefaultIfNonexistent();
            ScrollDelay.SetDefaultIfNonexistent();
        }

        public void SaveSettings()
        {
            Logger.Log("Writing settings INI.");

            ApplyDefaults();
            // CleanUpLegacySettings();

            // RA1 reads MultiplayerScoreVolume instead of ScoreVolume
            if (ClientConfiguration.Instance.ClientGameType == ClientType.RA)
                GameSettingsIni.SetDoubleValue(OPTIONS, "MultiplayerScoreVolume", ScoreVolume.Value);

            // 客户端专有项写客户端设置 INI，游戏侧参数写游戏自身 INI（与官方客户端共用）。
            SettingsIni.WriteIniFile();

            if (!ReferenceEquals(GameSettingsIni, SettingsIni))
                GameSettingsIni.WriteIniFile();

            SyncGameSettingsIni();

            SettingsSaved?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 启动前守卫：只补齐游戏启动必需、且游戏 INI 里缺失或非法（≤0）的键。
        /// 游戏侧参数以游戏 INI 本身为准（与官方 CnCNet 客户端共用同一文件），
        /// 这里不覆盖已有值——否则仅修改客户端设置也会把官方客户端写入的分辨率冲掉。
        /// - 分辨率：缺失或 ≤0 会以 0×0 建屏，触发 GScreenClass::DoBlit 崩溃；
        /// - [Intro] Play=no：本机 ddraw 环境下播开场/Logo 同样崩溃。
        /// </summary>
        public void SyncGameSettingsIni()
        {
            try
            {
                IniFile gameIni = GameSettingsIni;
                bool changed = false;

                string widthSection = IngameScreenWidth.IniSectionName;
                string widthKey = IngameScreenWidth.IniKeyName;
                if (gameIni.GetIntValue(widthSection, widthKey, 0) <= 0)
                {
                    gameIni.SetIntValue(widthSection, widthKey, DEFAULT_INGAME_WIDTH);
                    changed = true;
                }

                string heightSection = IngameScreenHeight.IniSectionName;
                string heightKey = IngameScreenHeight.IniKeyName;
                if (gameIni.GetIntValue(heightSection, heightKey, 0) <= 0)
                {
                    gameIni.SetIntValue(heightSection, heightKey, DEFAULT_INGAME_HEIGHT);
                    changed = true;
                }

                if (!string.Equals(gameIni.GetStringValue("Intro", "Play", string.Empty), "no", StringComparison.OrdinalIgnoreCase))
                {
                    gameIni.SetStringValue("Intro", "Play", "no");
                    changed = true;
                }

                if (changed)
                    gameIni.WriteIniFile();
            }
            catch (Exception ex)
            {
                Logger.Log("Failed to sync game settings INI: " + ex);
            }
        }

        public bool IsGameFiltersApplied()
            => ShowFriendGamesOnly.Value != DEFAULT_SHOW_FRIENDS_ONLY_GAMES
               || HideLockedGames.Value != DEFAULT_HIDE_LOCKED_GAMES
               || HidePasswordedGames.Value != DEFAULT_HIDE_PASSWORDED_GAMES
               || HideIncompatibleGames.Value != DEFAULT_HIDE_INCOMPATIBLE_GAMES
               || MaxPlayerCount.Value != DEFAULT_MAX_PLAYER_COUNT
               || HasGameOptionFilters();

        public void ResetGameFilters()
        {
            ShowFriendGamesOnly.Value = DEFAULT_SHOW_FRIENDS_ONLY_GAMES;
            HideLockedGames.Value = DEFAULT_HIDE_LOCKED_GAMES;
            HideIncompatibleGames.Value = DEFAULT_HIDE_INCOMPATIBLE_GAMES;
            HidePasswordedGames.Value = DEFAULT_HIDE_PASSWORDED_GAMES;
            MaxPlayerCount.Value = DEFAULT_MAX_PLAYER_COUNT;
            ResetGameOptionFilters();
        }

        /// <summary>
        /// Checks if any game option filters are set.
        /// </summary>
        private bool HasGameOptionFilters()
        {
            var section = SettingsIni.GetSection(GAME_OPTION_FILTERS);
            return section != null && section.Keys.Count > 0;
        }

        /// <summary>
        /// Clears all game option filters.
        /// </summary>
        private void ResetGameOptionFilters()
        {
            var section = SettingsIni.GetSection(GAME_OPTION_FILTERS);
            section?.RemoveAllKeys();
        }

        /// <summary>
        /// Used to remove old sections/keys to avoid confusion when viewing the ini file directly.
        /// </summary>
        private void CleanUpLegacySettings()
            => SettingsIni.GetSection(GAME_FILTERS).RemoveKey("SortAlpha");

        /// <summary>
        /// Previously, favorite maps were stored under a single key under the [Options] section.
        /// This attempts to read in that legacy key.
        /// </summary>
        /// <param name="iniFile"></param>
        /// <returns>Whether or not legacy favorites were loaded.</returns>
        private bool LoadLegacyFavoriteMaps(IniFile iniFile)
        {
            var legacyFavoriteMaps = new StringListSetting(iniFile, OPTIONS, FAVORITE_MAPS, new List<string>());
            if (!legacyFavoriteMaps.Value?.Any() ?? true)
                return false;

            foreach (string favoriteMapKey in legacyFavoriteMaps.Value)
                FavoriteMaps.Add(favoriteMapKey);

            // remove the old key
            iniFile.GetSection(OPTIONS).RemoveKey(FAVORITE_MAPS);
            return true;
        }
    }
}
