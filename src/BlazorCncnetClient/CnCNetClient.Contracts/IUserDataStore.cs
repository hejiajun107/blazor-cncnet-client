namespace CnCNetClient.Contracts;

/// <summary>最近玩家条目（只读快照，供插件读取）。</summary>
/// <param name="PlayerName">玩家昵称。</param>
/// <param name="GameName">对局名称。</param>
/// <param name="GameTime">对局时间（UTC）。</param>
public sealed record RecentPlayerInfo(string PlayerName, string GameName, DateTime GameTime);

/// <summary>
/// 客户端用户数据（好友 / 忽略 / 最近玩家）的稳定访问面。
/// </summary>
/// <remarks>
/// 实现由宿主 <c>CnCNetUserData</c> 提供；列表为实时快照，修改通过 Toggle 方法完成，
/// 宿主负责在应用退出时持久化。
/// </remarks>
public interface IUserDataStore
{
    /// <summary>好友昵称列表。</summary>
    IReadOnlyList<string> FriendList { get; }

    /// <summary>忽略用户 ident 列表。</summary>
    IReadOnlyList<string> IgnoreList { get; }

    /// <summary>最近玩家列表（按加入顺序）。</summary>
    IReadOnlyList<RecentPlayerInfo> RecentList { get; }

    /// <summary>是否好友。</summary>
    bool IsFriend(string name);

    /// <summary>是否被忽略（ident）。</summary>
    bool IsIgnored(string ident);

    /// <summary>添加/移除好友。</summary>
    void ToggleFriend(string name);

    /// <summary>添加/移除忽略用户。</summary>
    void ToggleIgnoreUser(string ident);

    /// <summary>记录一局游戏的最近玩家。</summary>
    void AddRecentPlayers(IEnumerable<string> recentPlayerNames, string gameName);
}
