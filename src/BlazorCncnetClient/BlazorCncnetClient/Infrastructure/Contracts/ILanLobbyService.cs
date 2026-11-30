using CnCNetClient.Domain.LAN;
using CnCNetClient.Online;

namespace BlazorCncnetClient.Infrastructure;

/// <summary>
/// LAN 大厅服务契约：UDP 广播发现、游戏列表、聊天与玩家列表。
/// </summary>
/// <remarks>由 <see cref="LanLobbyService"/> 实现并以别名注册；可选扩展点（仅 LAN 相关插件使用）。</remarks>
public interface ILanLobbyService
{
    event Action? StateChanged;

    List<HostedLANGame> Games { get; }
    List<ChatMessage> ChatMessages { get; }
    bool IsRunning { get; }
    string LastError { get; }
    int ChatColorIndex { get; set; }
    IReadOnlyList<string> PlayerNames { get; }
    string LocalGame { get; }

    void Start();
    void Stop();
    void SendChat(string text);
}
