using CnCNetClient.Contracts;
using CnCNetClient.Core;

namespace BlazorCncnetClient.Infrastructure.Contracts;

/// <summary>
/// <see cref="IClientSettings"/> 的默认实现：转发到既有 <see cref="UserINISettings.Instance"/>。
/// </summary>
/// <remarks>
/// 仅包装最常用设置项；完整强类型设置仍由 <see cref="UserINISettings"/> 提供（兼容 shim）。
/// </remarks>
public sealed class ClientSettingsAdapter : IClientSettings
{
    private static UserINISettings Ini => UserINISettings.Instance;

    public string Translation
    {
        get => Ini.Translation.Value;
        set => Ini.Translation.Value = value;
    }

    public string PlayerName
    {
        get => Ini.PlayerName.Value;
        set => Ini.PlayerName.Value = value;
    }

    public string ClientTheme
    {
        get => Ini.ClientTheme.Value;
        set => Ini.ClientTheme.Value = value;
    }

    public bool CheckForUpdates
    {
        get => Ini.CheckForUpdates.Value;
        set => Ini.CheckForUpdates.Value = value;
    }

    public bool WindowedMode
    {
        get => Ini.WindowedMode.Value;
        set => Ini.WindowedMode.Value = value;
    }

    public string GetValue(string section, string key, string fallback) => Ini.GetValue(section, key, fallback);

    public void Save() => Ini.SaveSettings();
}
