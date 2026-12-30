using System.Text.Json;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using Xunit;

namespace MC1.Core.Tests;

public sealed class RepeaterStudioTests
{
    [Fact]
    public void ConfirmationDefaultsOnAndExplicitChoicePersists()
    {
        var file = Path.Combine(Path.GetTempPath(), $"xcan-sends-{Guid.NewGuid():N}.json");
        try
        {
            Assert.True(new SettingsStore(file).Current.ConfirmRepeaterCommands);
            File.WriteAllText(file, "{}");
            var previous = new SettingsStore(file);
            Assert.True(previous.Current.ConfirmRepeaterCommands);
            previous.Update(s => s.ConfirmRepeaterCommands = false);
            var immediate = new SettingsStore(file);
            Assert.False(immediate.Current.ConfirmRepeaterCommands);
            immediate.Update(s => s.ConfirmRepeaterCommands = true);
            Assert.True(new SettingsStore(file).Current.ConfirmRepeaterCommands);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task NotebookSurvivesReopenAndIsScopedToRadioAndFullKey()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        foreach (var radio in new[] { "A", "B" }) db.UpsertRadio(new RadioRecord { Id = radio, PublicKey = new byte[32] });
        var first = new byte[32];
        var second = new byte[32];
        second[^1] = 1;
        var book = new RepeaterNotebook("Battery changed", ["get tx"], [new(42, new() { ["tx"] = "20" })]);
        db.SaveRepeaterNotes("A", first, book);
        db.SaveRepeaterNotes("B", first, RepeaterNotebook.Empty with { Note = "Separate radio" });
        var opened = new AppDatabase(db.Path);
        Assert.Contains(Convert.ToHexString(first), opened.ManagedRepeaters("A"));
        var restored = opened.RepeaterNotes("A", first);
        Assert.Equal(book.Note, restored.Note);
        Assert.Equal("get tx", Assert.Single(restored.Favourites));
        Assert.Equal("20", Assert.Single(restored.Snapshots).Values["tx"]);
        Assert.Empty(opened.RepeaterNotes("A", second).Note);
        Assert.Throws<ArgumentException>(() => db.SaveRepeaterNotes("A", first, book with { Favourites = ["password test"] }));
        Assert.Throws<ArgumentException>(() => db.SaveRepeaterNotes("A", first, book with
            { Snapshots = [new(43, new() { ["guest.password"] = "secret" })] }));
        db.DeleteRadioData("A");
        Assert.Empty(opened.ManagedRepeaters("A"));
        Assert.Equal("Separate radio", opened.RepeaterNotes("B", first).Note);
        opened.SaveRepeaterNotes("B", first, RepeaterNotebook.Empty);
        Assert.Empty(opened.ManagedRepeaters("B"));
    }

    [Fact]
    public void BeforeAndAfterDistinguishesUnavailableFieldsAndDoesNotCaptureSecrets()
    {
        var before = RepeaterSnapshot.Capture(1, new Dictionary<string, CliResponse>
        {
            ["get name"] = new CliResponse.Name("Hill"),
            ["get tx"] = new CliResponse.TxPower(17),
            ["get radio"] = new CliResponse.Radio(910.525, 31.25, 7, 5),
            ["get guest.password"] = new CliResponse.Raw("secret"),
            ["get owner.info"] = new CliResponse.OwnerInfo("secret"),
            ["get repeat"] = new CliResponse.Error("secret")
        });
        Assert.Equal("910.525,31.25,7,5", before.Values["radio"]);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(before));
        var after = RepeaterSnapshot.Capture(2, new Dictionary<string, CliResponse>
        {
            ["get name"] = new CliResponse.Name("Hill"),
            ["get tx"] = new CliResponse.TxPower(20),
            ["get repeat"] = new CliResponse.RepeatMode(false),
            ["get radio"] = new CliResponse.Error("timeout")
        });
        var changes = before.CompareTo(after).ToDictionary(c => c.Key);
        Assert.Equal(3, changes.Count);
        Assert.Equal("17", changes["tx"].Before);
        Assert.Equal("20", changes["tx"].After);
        Assert.Null(changes["radio"].After);
        Assert.Null(changes["repeat"].Before);
        Assert.Equal("off", changes["repeat"].After);
    }

    [Theory]
    [InlineData("get radio", true)]
    [InlineData("GET TX", true)]
    [InlineData("get guest.password", false)]
    [InlineData("get name\nreboot", false)]
    [InlineData("set tx 15", false)]
    [InlineData("clock sync", false)]
    [InlineData("erase", false)]
    public void OnlyKnownReadCommandsAreEligibleForFavourites(string command, bool eligible) =>
        Assert.Equal(eligible, RepeaterCommands.IsQuery(command));

    [Theory]
    [InlineData("radio", "910.525,62.5,7,5", true)]
    [InlineData("radio", "NaN,62.5,7,5", false)]
    [InlineData("radio", "910.525,62.5,7,3", false)]
    [InlineData("lat", "90.1", false)]
    [InlineData("lon", "-80.15", true)]
    [InlineData("tx", "20\nreboot", false)]
    [InlineData("name", "⚠ timeout", false)]
    [InlineData("advert.interval", "-60", false)]
    public void SettingsValidateBeforeEitherChangeIsSent(string field, string value, bool valid) =>
        Assert.Equal(valid, RepeaterCommands.ValidValue(field, value));

    [Fact]
    public void HistoryKeepsValidReadingsAndSkipsBrokenPayloads()
    {
        Assert.Equal("Temperature 21 °C", RepeaterCommands.TelemetrySummary("""[{"name":"Temperature","text":"21 °C"}]"""));
        Assert.Null(RepeaterCommands.TelemetrySummary("[{"));
        Assert.Null(RepeaterCommands.TelemetrySummary("[null]"));
    }
}
