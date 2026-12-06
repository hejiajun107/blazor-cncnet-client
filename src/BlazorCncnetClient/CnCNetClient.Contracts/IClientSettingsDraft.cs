namespace CnCNetClient.Contracts;

/// <summary>设置页提供给插件组件的草稿。随页面的保存或取消一起处理。</summary>
public interface IClientSettingsDraft
{
    string GetValue(string section, string key, string fallback);
    void SetValue(string section, string key, string value);
}
