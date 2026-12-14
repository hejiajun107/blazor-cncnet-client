namespace CnCNetClient.Online
{
    /// <summary>
    /// The type of a CnCNet IRC network message.
    /// </summary>
    public enum QueuedMessageType
    {
        UNDEFINED,
        CHAT_MESSAGE,
        SYSTEM_MESSAGE,
        GAME_SETTINGS_MESSAGE,
        /// <summary>
        /// GO（地图/模式/种子/游戏选项）与 GSETTINGS（房名/人数/技能/密码）原先共用
        /// GAME_SETTINGS_MESSAGE：同一 tick 内连续入队时后一条会把前一条顶掉（AddSpecialQueuedMessage
        /// 按类型替换），导致新加入的玩家收不到 GO。这里给 GO 单独一个类型，两者各自去重互不覆盖。
        /// </summary>
        GAME_OPTIONS_MESSAGE,
        GAME_PLAYERS_MESSAGE,
        GAME_PLAYERS_READY_STATUS_MESSAGE,
        GAME_LOCKED_MESSAGE,
        GAME_GET_READY_MESSAGE,
        GAME_NOTIFICATION_MESSAGE,
        GAME_HOSTING_MESSAGE,
        GAME_CHEATER_MESSAGE,
        GAME_BROADCASTING_MESSAGE,
        WHOIS_MESSAGE,
        INSTANT_MESSAGE,
        GAME_PLAYERS_EXTRA_MESSAGE,
    }
}
