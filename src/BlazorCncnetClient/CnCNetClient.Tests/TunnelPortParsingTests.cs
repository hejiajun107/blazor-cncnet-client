using CnCNetClient.Domain.Multiplayer.CnCNet;
using Xunit;

namespace CnCNetClient.Tests;

/// <summary>
/// 隧道服务返回的有符号 16 位编号解析（<see cref="CnCNetTunnel.ParsePlayerPorts"/>）。
/// </summary>
public sealed class TunnelPortParsingTests
{
    [Fact]
    public void NormalizesSignedSixteenBitIds()
    {
        Assert.Equal([10639, 64640, 37421, 64576], CnCNetTunnel.ParsePlayerPorts("[10639,-896,-28115,-960]"));
    }

    [Fact]
    public void KeepsPositiveIdsUntouched()
    {
        Assert.Equal([1701, 15741, 6109, 19225], CnCNetTunnel.ParsePlayerPorts("[1701,15741,6109,19225]"));
    }

    [Fact]
    public void BoundaryValuesFollowUnsignedSixteenBitRange()
    {
        // -1 → 65535；紧随其后的 65535 视为重复；0 无效；65537 越界
        Assert.Equal([65535, 1, 1023, 1024], CnCNetTunnel.ParsePlayerPorts("[-1,65535,0,1,1023,1024,65537]"));
    }

    [Fact]
    public void DropsDuplicates()
    {
        Assert.Equal([100, 200], CnCNetTunnel.ParsePlayerPorts("[100,100,-65436,200]"));
    }

    [Fact]
    public void SkipsMalformedEntries()
    {
        Assert.Equal([2], CnCNetTunnel.ParsePlayerPorts("[a,,2, ]"));
    }

    [Fact]
    public void ReturnsEmptyForBlankPayload()
    {
        Assert.Empty(CnCNetTunnel.ParsePlayerPorts(""));
        Assert.Empty(CnCNetTunnel.ParsePlayerPorts("[]"));
    }
}
