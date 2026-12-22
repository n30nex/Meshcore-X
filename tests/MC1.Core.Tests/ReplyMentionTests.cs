using MC1.Core.Utilities;
using Xunit;

namespace MC1.Core.Tests;

public class ReplyMentionTests
{
    [Theory]
    [InlineData("Radio North", "Hello", "@[Radio North] Hello")]
    [InlineData("Éric", "🌲\nOn the trail", "@[Éric] 🌲\nOn the trail")]
    [InlineData("Radio", "@[radio] OK", "@[radio] OK")]
    [InlineData("Radio", "@[Other] OK", "@[Radio] @[Other] OK")]
    [InlineData("Radio", "", "")]
    [InlineData("", "Hello", "Hello")]
    public void ReplyUsesOnlyMentionAndTypedText(string sender, string draft, string expected)
    {
        var payload = MentionUtilities.WithReplyMention(sender, draft);
        Assert.Equal(expected, payload);
        if (sender.Length > 0 && draft.Length > 0)
            Assert.True(MentionUtilities.ContainsSelfMention(payload, sender));
    }
}
