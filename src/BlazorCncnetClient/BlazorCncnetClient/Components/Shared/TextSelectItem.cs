namespace BlazorCncnetClient.Components.Shared;

/// <summary>自绘下拉（<see cref="TextSelect"/>）的一项：字符串值 + 显示文本。</summary>
public sealed record TextSelectItem(string Value, string Label);
