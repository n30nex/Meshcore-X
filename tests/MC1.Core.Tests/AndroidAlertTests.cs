using Xcan.Mobile;
using Xunit;

namespace MC1.Core.Tests;

public class AndroidAlertTests
{
    [Fact]
    public void CanRecoverTheSameChatAfterRestartWithoutCrossingProfiles()
    {
        string? state = null;
        var table = new AlertRoutes(null, x => state = x);
        var token = table.For("radio-a", "ch:2");
        Assert.True(Guid.TryParseExact(token, "N", out _));
        Assert.Equal(token, table.For("radio-a", "ch:2"));
        var other = table.For("radio-b", "ch:2");
        Assert.NotEqual(token, other);
        var restored = new AlertRoutes(state, x => state = x);
        Assert.Equal("ch:2", restored.Resolve("radio-a", token));
        Assert.Null(restored.Resolve("radio-b", token));
        Assert.Null(restored.Resolve(null, token));
        Assert.Null(restored.Resolve("radio-a", "ch:2"));
        Assert.Equal(token, restored.Remove("radio-a", "ch:2"));
        var afterRead = new AlertRoutes(state, _ => { });
        Assert.Null(afterRead.Resolve("radio-a", token));
        Assert.Equal("ch:2", afterRead.Resolve("radio-b", other));
    }

    [Fact]
    public void DiscardOldDestinationsAndRecoverFromInvalidState()
    {
        var table = new AlertRoutes("broken", _ => { });
        var old = table.For("a", "dm:old");
        var current = table.For("a", "ch:1");
        for (var i = 0; i < 100; i++)
        {
            table.For("a", $"dm:{i}");
            Assert.Equal(current, table.For("a", "ch:1"));
        }
        Assert.Null(table.Resolve("a", old));
        Assert.Equal("ch:1", table.Resolve("a", current));
    }
}
