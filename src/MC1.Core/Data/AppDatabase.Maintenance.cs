using Dapper;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    public bool QuickCheck()
    {
        using var db = Open();
        // Never export the raw result. SQLite can include table names or row identifiers.
        return db.QueryFirstOrDefault<string>("PRAGMA quick_check(1)") == "ok";
    }

    internal int TrimRxByAge(string radio, int days, long now)
    {
        if (days is not (7 or 30 or 90)) return 0;
        var cutoff = now - days * 86_400_000L;
        using var db = Open();
        return db.Execute("DELETE FROM RxLog WHERE RadioId=@radio AND ReceivedAt < @cutoff",
            new { radio, cutoff }, commandTimeout: 2);
    }
}
