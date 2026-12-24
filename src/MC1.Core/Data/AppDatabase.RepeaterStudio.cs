using System.Text.Json;
using Dapper;
using MC1.Core.Services;

namespace MC1.Core.Data;

public sealed record RepeaterNotebook(string Note, string[] Favourites, RepeaterSnapshot[] Snapshots)
{
    public static RepeaterNotebook Empty { get; } = new("", [], []);
}

public sealed partial class AppDatabase
{
    // Optional local data, separate from exported contacts and credentials. The radio FK also
    // removes these records when DeleteRadioData runs. Opening Studio alone creates nothing.
    public RepeaterNotebook RepeaterNotes(string radio, byte[] key)
    {
        using var c = Open();
        if (c.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='RepeaterStudio'") == 0)
            return RepeaterNotebook.Empty;
        var data = c.QuerySingleOrDefault<string>("SELECT Data FROM RepeaterStudio WHERE RadioId=@radio AND PublicKey=@key", new { radio, key });
        return data == null ? RepeaterNotebook.Empty : JsonSerializer.Deserialize<RepeaterNotebook>(data) ?? throw new JsonException();
    }

    public HashSet<string> ManagedRepeaters(string radio)
    {
        using var c = Open();
        if (c.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='RepeaterStudio'") == 0)
            return [];
        return c.Query<string>("SELECT hex(PublicKey) FROM RepeaterStudio WHERE RadioId=@radio", new { radio })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public void SaveRepeaterNotes(string radio, byte[] key, RepeaterNotebook notebook)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(radio);
        if (key.Length != 32 || notebook.Note.Length > 2000 || notebook.Favourites.Length > 12 ||
            notebook.Favourites.Any(cmd => !RepeaterCommands.IsQuery(cmd)) || notebook.Snapshots.Length > 12 ||
            notebook.Snapshots.Any(s => s.Values.Any(kv =>
                kv.Key is not ("name" or "radio" or "tx" or "repeat" or "advert.interval" or "flood.advert.interval" or "flood.max" or "lat" or "lon")
                || !RepeaterCommands.ValidValue(kv.Key, kv.Value))))
            throw new ArgumentException("Invalid repeater notebook.");
        using var c = Open();
        c.Execute("""
            CREATE TABLE IF NOT EXISTS RepeaterStudio(
              RadioId TEXT NOT NULL REFERENCES Radios(Id) ON DELETE CASCADE,
              PublicKey BLOB NOT NULL, Data TEXT NOT NULL, PRIMARY KEY (RadioId,PublicKey));
            """);
        if (notebook.Note.Length == 0 && notebook.Snapshots.Length == 0 && notebook.Favourites.Length == 0)
            c.Execute("DELETE FROM RepeaterStudio WHERE RadioId=@radio AND PublicKey=@key", new { radio, key });
        else
            c.Execute("""
                INSERT INTO RepeaterStudio(RadioId,PublicKey,Data) VALUES(@radio,@key,@data)
                ON CONFLICT(RadioId,PublicKey) DO UPDATE SET Data=excluded.Data
                """, new { radio, key, data = JsonSerializer.Serialize(notebook) });
    }
}
