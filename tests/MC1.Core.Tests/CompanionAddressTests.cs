using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public class CompanionAddressTests
{
    [Theory]
    [InlineData(" tcp://radio.local:5252 ", "5000", "radio.local", 5252)]
    [InlineData("10.0.0.3", "", "10.0.0.3", 5000)]
    [InlineData("radio", "1700", "radio", 1700)]
    [InlineData("[::1]:5001", "5000", "::1", 5001)]
    [InlineData("2001:db8:1:2:3:4:5:6", "1234", "2001:db8:1:2:3:4:5:6", 1234)]
    public void AddressesRoundTrip(string raw, string port, string host, int expected)
    {
        Assert.True(CompanionAddress.TryParse(raw, port, out var target, out _));
        Assert.Equal(ConnectionKind.Tcp, target.Kind);
        Assert.Equal(host, target.Address);
        Assert.Equal(expected, target.Port);
        Assert.True(CompanionAddress.TryParse(target.DisplayName!, "", out var saved, out _));
        Assert.True(RadioLinkRules.SameEndpoint(target, saved));
    }

    [Theory]
    [InlineData("http://radio")]
    [InlineData("tcp://user@radio:5000")]
    [InlineData("host:abc")]
    [InlineData("radio:0")]
    [InlineData("radio:65536")]
    [InlineData("radio:")]
    [InlineData("[::1]foo")]
    [InlineData("radio.local/path")]
    [InlineData("10.4.999.1")]
    [InlineData(":5000")]
    public void InvalidInputNeverDials(string value) =>
        Assert.False(CompanionAddress.TryParse(value, "5000", out _, out _));
}
