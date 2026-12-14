using CnCNetClient.Contracts;
using Serilog;

namespace BlazorCncnetClient.Infrastructure.Online;

/// <summary>
/// 按 LocalGame 解析在线开局适配器（插件在 <c>RegisterServices</c> 中注册 <see cref="IOnlineGameAdapter"/>）。
/// 每个 LocalGame 至多生效一个实现：出现多个匹配时记录冲突并全部禁用，回退内置开局流程。
/// </summary>
/// <remarks>
/// 未安装适配器时所有查询都返回「不接管」，宿主行为与改造前完全一致。
/// </remarks>
public sealed class OnlineGameAdapterRegistry
{
    private readonly Dictionary<string, IOnlineGameAdapter> _adapters = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _conflicts = new(StringComparer.OrdinalIgnoreCase);

    public OnlineGameAdapterRegistry(IEnumerable<IOnlineGameAdapter> adapters)
    {
        foreach (IOnlineGameAdapter adapter in adapters)
        {
            string gameId = adapter.LocalGameId?.Trim() ?? string.Empty;
            if (gameId.Length == 0)
            {
                Log.Error("在线开局适配器 {Adapter} 未声明 LocalGameId，已忽略", adapter.GetType().FullName);
                continue;
            }

            if (_adapters.ContainsKey(gameId) || _conflicts.Contains(gameId))
            {
                // 冲突：后续同名适配器一律不生效，且此前已注册的也作废（避免静默选中其中一个）
                _adapters.Remove(gameId);
                _conflicts.Add(gameId);
                Log.Error("LocalGame \"{LocalGame}\" 注册了多个在线开局适配器，已全部禁用并回退内置开局", gameId);
                continue;
            }

            _adapters[gameId] = adapter;
        }
    }

    /// <summary>是否存在解析冲突的 LocalGame。</summary>
    public IReadOnlyCollection<string> Conflicts => _conflicts;

    /// <summary>解析指定 LocalGame 的适配器；无适配器或存在冲突时返回 null。</summary>
    public IOnlineGameAdapter? Resolve(string? localGameId)
    {
        if (string.IsNullOrWhiteSpace(localGameId))
            return null;
        return _adapters.TryGetValue(localGameId, out IOnlineGameAdapter? adapter) ? adapter : null;
    }
}
