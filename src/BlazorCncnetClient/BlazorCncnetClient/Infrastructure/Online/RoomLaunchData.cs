using System.Collections.Generic;
using System.Text;
using CnCNetClient.Domain;
using CnCNetClient.Domain.Multiplayer;

namespace BlazorCncnetClient.Infrastructure.Online;

/// <summary>
/// 一局开局的冻结数据：<c>TryBegin</c> 时一次性复制，之后房间里的编辑不会影响本局写盘。
/// </summary>
/// <remarks>
/// <see cref="Fingerprint"/> 只覆盖「影响开局一致性」的字段（地图、种子、阵营/颜色/队伍/出生点、AI、选项、队伍出生映射），
/// 不含就绪状态与隧道端口：前者随时可改，后者由申请编号时写入。
/// </remarks>
internal sealed record RoomLaunchData(
    GameModeMap Map,
    int RandomSeed,
    int SideCount,
    bool IsHost,
    string TunnelAddress,
    int TunnelPort,
    IReadOnlyDictionary<string, PlayerInfo> Players,
    IReadOnlyList<PlayerInfo> AIPlayers,
    List<TeamStartMapping> TeamStartMappings,
    IReadOnlyList<GameSessionOption> GameOptions,
    string Fingerprint)
{
    /// <summary>按姓名取冻结的真人数据；不存在返回 null。</summary>
    public PlayerInfo? Find(string name)
        => Players.TryGetValue(name, out PlayerInfo? player) ? player : null;

    /// <summary>构造一致性指纹（顺序敏感，用于判断准备期间开局数据是否被改动）。</summary>
    public static string BuildFingerprint(
        GameModeMap map,
        int randomSeed,
        int sideCount,
        IEnumerable<PlayerInfo> players,
        IEnumerable<PlayerInfo> aiPlayers,
        IEnumerable<TeamStartMapping> teamStartMappings,
        IEnumerable<GameSessionOption> gameOptions)
    {
        var sb = new StringBuilder(256);
        sb.Append(map.Map.BaseFilePath).Append('|')
          .Append(map.GameMode.Name).Append('|')
          .Append(randomSeed).Append('|')
          .Append(sideCount).Append('|');

        foreach (PlayerInfo player in players)
        {
            sb.Append(player.Name).Append(',')
              .Append(player.SideId).Append(',')
              .Append(player.ColorId).Append(',')
              .Append(player.TeamId).Append(',')
              .Append(player.StartingLocation).Append(';');
        }

        sb.Append('|');
        foreach (PlayerInfo ai in aiPlayers)
        {
            sb.Append(ai.Name).Append(',')
              .Append(ai.SideId).Append(',')
              .Append(ai.ColorId).Append(',')
              .Append(ai.TeamId).Append(',')
              .Append(ai.StartingLocation).Append(';');
        }

        sb.Append('|');
        foreach (TeamStartMapping mapping in teamStartMappings)
            sb.Append(mapping.TeamId).Append(',').Append(mapping.StartingWaypoint).Append(';');

        sb.Append('|');
        foreach (GameSessionOption option in gameOptions)
            sb.Append(option.Name).Append('=').Append(option.GetPersistedValue()).Append(';');

        return sb.ToString();
    }
}
