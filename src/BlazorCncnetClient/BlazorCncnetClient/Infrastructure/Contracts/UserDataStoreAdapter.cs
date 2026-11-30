using CnCNetClient.Contracts;
using CnCNetClient.Online;

namespace BlazorCncnetClient.Infrastructure.Contracts;

/// <summary>
/// <see cref="IUserDataStore"/> 的默认实现：包装既有 <see cref="CnCNetUserData"/>。
/// </summary>
/// <remarks>
/// 宿主仍以 <see cref="CnCNetUserData"/> 为唯一实例（单例），本适配器只做只读投影与方法转发，
/// 好友/忽略/最近列表的持久化语义完全不变。
/// </remarks>
public sealed class UserDataStoreAdapter : IUserDataStore
{
    private readonly CnCNetUserData _userData;

    public UserDataStoreAdapter(CnCNetUserData userData)
    {
        _userData = userData;
    }

    public IReadOnlyList<string> FriendList => _userData.FriendList;

    public IReadOnlyList<string> IgnoreList => _userData.IgnoreList;

    public IReadOnlyList<RecentPlayerInfo> RecentList =>
        _userData.RecentList
            .Select(rp => new RecentPlayerInfo(rp.PlayerName, rp.GameName, rp.GameTime))
            .ToList();

    public bool IsFriend(string name) => _userData.IsFriend(name);

    public bool IsIgnored(string ident) => _userData.IsIgnored(ident);

    public void ToggleFriend(string name) => _userData.ToggleFriend(name);

    public void ToggleIgnoreUser(string ident) => _userData.ToggleIgnoreUser(ident);

    public void AddRecentPlayers(IEnumerable<string> recentPlayerNames, string gameName)
        => _userData.AddRecentPlayers(recentPlayerNames, gameName);
}
