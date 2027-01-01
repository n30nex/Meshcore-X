using System.Security.Cryptography;
using System.Text.Json;
using MC1.Core.Data;
using Microsoft.Data.Sqlite;

namespace MC1.Core.Services;

/// <summary>A private, user-carried copy for another XCAN profile. Never executes a supplied schema,
/// imports a session, or schedules a write to a physical radio.</summary>
public static class ProfileTransfer
{
    public const int Limit = 64 * 1024 * 1024;
    private static readonly byte[] Header = "XCAN19P1"u8.ToArray();
    private const int Prefix = 8 + 16 + 12 + 16;
    private sealed record Style(string Theme, double ChatFontSize, bool CompactChatList, bool CompactLayout,
        bool UseMetricUnits, bool AdvancedMode, bool UseTwentyFourHourTime, double BubbleSpacing, bool StartOnHome);
    private sealed record Sheet(string[] Columns, List<object?[]> Rows);
    private sealed record Package(string Radio, Style Appearance, Dictionary<string,Sheet> Data);
    private static readonly string[] Tables = ["Radios","Contacts","BlockedSenders","Channels","RemoteSessions","Messages",
        "RoomMessages","RxLog","MessageRepeats","Reactions","ChatBookmarks","ChatQuickReplies"];

    private static string Filter(string table) => table switch
    {
        "Radios" => "Id=@radio",
        "MessageRepeats" => "MessageId IN (SELECT Id FROM Messages WHERE RadioId=@radio)",
        "RoomMessages" => "SessionId IN (SELECT Id FROM RemoteSessions WHERE RadioId=@radio)",
        _ => "RadioId=@radio"
    };

    // XCAN19P1 is a file format, not a dump of every column in the current database.
    // Pin the 1.11.3 fields. New local columns keep their defaults on import, and never
    // silently become part of an export. Never use names supplied by an import as SQL.
    private static readonly Dictionary<string, string> PortableColumns = new()
    {
        ["Radios"] = "Id,Name,PublicKey,Model,FirmwareVersion,FirmwareBuild,FirmwareCode,MaxContacts,MaxChannels,LastContactSync,LastConnected,OcvPreset,CustomOcv,KnownRegions,LastChannelSync",
        ["Contacts"] = "Id,RadioId,PublicKey,Name,Nickname,Type,TypeRaw,Flags,OutPathLength,OutPath,LastAdvert,Latitude,Longitude,LastModified,IsBlocked,NotificationLevel,LastMessageAt,UnreadCount,UnreadMentions,LastHeard,InboundHops,DraftText,IsPinned",
        ["BlockedSenders"] = "RadioId,Name,BlockedAt",
        ["Channels"] = "Id,RadioId,Idx,Name,Secret,LastMessageAt,UnreadCount,UnreadMentions,NotificationLevel,FloodScope,DraftText,IsPinned",
        ["RemoteSessions"] = "Id,RadioId,PublicKey,Name,IsRoom,LastSyncTimestamp,UnreadCount,LastActivity,NotificationLevel,IsPinned,DraftText",
        ["Messages"] = "Id,RadioId,ContactId,ChannelIndex,Text,Timestamp,CreatedAt,SortDate,Direction,Status,TextType,AckCode,PathLength,Snr,PathNodes,SenderKeyPrefix,SenderName,IsRead,ReplyToId,RoundTripTime,HeardRepeats,SendCount,RetryAttempt,MaxRetryAttempts,DedupKey,ContainsSelfMention,MentionSeen,ReactionSummary,RouteType,RegionScope,SenderTimestamp,TimestampCorrected,LinkPreviewUrl,LinkPreviewTitle",
        ["RoomMessages"] = "Id,SessionId,AuthorKeyPrefix,AuthorName,Text,Timestamp,CreatedAt,IsFromSelf,Status,DedupKey,AckCode,RetryAttempt",
        ["RxLog"] = "Id,RadioId,ReceivedAt,Snr,Rssi,RouteType,PayloadType,PayloadVersion,PathLength,PathNodes,PacketPayload,RawPayload,PacketHash,ChannelIndex,ChannelName,DecryptStatus,FromContactName,SenderTimestamp,DecodedText,TransportCode,RegionScope",
        ["MessageRepeats"] = "Id,MessageId,ReceivedAt,PathNodes,PathLength,Snr,Rssi,RxLogEntryId",
        ["Reactions"] = "Id,MessageId,RadioId,Emoji,SenderName,MessageHash,RawText,ContactId,ChannelIndex,ReceivedAt,IsOutgoing",
        ["ChatBookmarks"] = "RadioId,ChatKey,ChannelId,MessageId,SavedAt",
        ["ChatQuickReplies"] = "RadioId,Replies",
    };

    private static (string Name,bool Blob)[] Shape(SqliteConnection db,SqliteTransaction tx,string table)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info({table})";
        using var reader = cmd.ExecuteReader();
        var blobs = new Dictionary<string, bool>();
        while (reader.Read()) blobs.Add(reader.GetString(1), reader.GetString(2).Equals("BLOB", StringComparison.OrdinalIgnoreCase));
        return PortableColumns[table].Split(',').Select(key => (key, blobs[key])).ToArray();
    }

    public sealed record Overview(int Contacts, int Messages, int Rx, long Bytes)
    {
        public bool Fits => Bytes <= Limit;
    }

    // Count the actual serialized bytes, including text escaping, blobs and the file header.
    // Buffer only a single record while checking. Export repeats the check on its own snapshot.
    public static Overview Inspect(AppDatabase source, string radio, AppSettings prefs, bool includeRx = true) =>
        Encode(source, radio, prefs, includeRx, Stream.Null);

    private static Overview Encode(AppDatabase source, string radio, AppSettings prefs, bool includeRx, Stream stream)
    {
        using var db = source.Open();
        using var tx = db.BeginTransaction(deferred:true);
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString(nameof(Package.Radio), radio);
        writer.WritePropertyName(nameof(Package.Appearance));
        JsonSerializer.Serialize(writer, new Style(prefs.Theme, prefs.ChatFontSize, prefs.CompactChatList, prefs.CompactLayout,
            prefs.UseMetricUnits, prefs.AdvancedMode, prefs.UseTwentyFourHourTime, prefs.BubbleSpacing, prefs.StartOnHome));
        writer.WriteStartObject(nameof(Package.Data));
        var counts = new Dictionary<string, int>();
        foreach (var name in Tables)
        {
            var columns = PortableColumns[name].Split(',');
            writer.WriteStartObject(name);
            writer.WritePropertyName(nameof(Sheet.Columns));
            JsonSerializer.Serialize(writer, columns);
            writer.WriteStartArray(nameof(Sheet.Rows));
            counts[name] = 0;
            if (includeRx || name != "RxLog")
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"SELECT {PortableColumns[name]} FROM {name} WHERE {Filter(name)}";
                cmd.Parameters.AddWithValue("@radio", radio);
                using var reader = cmd.ExecuteReader();
                var values = new object?[columns.Length];
                while (reader.Read())
                {
                    for (int i = 0; i < values.Length; i++)
                        values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                    JsonSerializer.Serialize(writer, values);
                    counts[name]++;
                    if (writer.BytesPending >= 65536) writer.Flush();
                    if (writer.BytesCommitted + writer.BytesPending + Prefix > Limit)
                        return new(0, 0, 0, Limit + 1L);
                }
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        if (counts["Radios"] != 1) throw new InvalidDataException("Choose an offline radio first.");
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        tx.Commit();
        return new(counts["Contacts"], counts["Messages"] + counts["RoomMessages"], counts["RxLog"], writer.BytesCommitted + Prefix);
    }

    public static byte[] Write(AppDatabase source, string radio, AppSettings prefs, string passphrase, bool includeRx = true)
    {
        if (passphrase.Length < 12) throw new ArgumentException("Use a passphrase of at least 12 characters.");
        using var buffer = new MemoryStream();
        try
        {
            var plan = Encode(source, radio, prefs, includeRx, buffer);
            if (!plan.Fits) throw new InvalidDataException("Profile exceeds the 64 MB transfer limit.");
            var output = new byte[checked((int)plan.Bytes)];
            Header.CopyTo(output,0);
            RandomNumberGenerator.Fill(output.AsSpan(8,28));
            using var aes = Key(passphrase,output);
            aes.Encrypt(output.AsSpan(24,12),buffer.GetBuffer().AsSpan(0, (int)buffer.Length),output.AsSpan(Prefix),output.AsSpan(36,16),Header);
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(buffer.GetBuffer()); }
    }

    private static AesGcm Key(string password,byte[] data)
    {
        var key=Rfc2898DeriveBytes.Pbkdf2(password,data.AsSpan(8,16),600000,HashAlgorithmName.SHA256,32);
        try { return new AesGcm(key,16); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public sealed class Import
    {
        private readonly Package _package;
        public string Radio=>_package.Radio;
        public int Messages=>_package.Data["Messages"].Rows.Count + _package.Data["RoomMessages"].Rows.Count;
        public int Contacts=>_package.Data["Contacts"].Rows.Count;
        public int Rx=>_package.Data["RxLog"].Rows.Count;
        internal Import(ReadOnlySpan<byte> plain)
        {
            _package=JsonSerializer.Deserialize<Package>(plain)??throw new InvalidDataException();
            if(Radio.Length!=64 || !Radio.All(Uri.IsHexDigit) || _package.Data.Count!=Tables.Length ||
                Tables.Any(t=>!_package.Data.ContainsKey(t)) || _package.Data["Radios"].Rows.Count!=1)
                throw new InvalidDataException("Invalid radio profile.");
            ValidateLinks();
        }

        // A file may have been made by somebody else. No child can attach to a different
        // radio's messages or sessions even if those IDs are already present on this device.
        private void ValidateLinks()
        {
            IEnumerable<string> Column(string table, string name)
            {
                var sheet = _package.Data[table];
                int i = Array.IndexOf(sheet.Columns, name);
                if (i < 0) throw new InvalidDataException("Missing profile column.");
                foreach (var row in sheet.Rows)
                {
                    if (row.Length != sheet.Columns.Length) throw new InvalidDataException("Incomplete profile row.");
                    if (row[i] is JsonElement { ValueKind: JsonValueKind.String } text)
                        yield return text.GetString()!;
                }
            }
            var messages = Column("Messages","Id").ToHashSet(StringComparer.Ordinal);
            var rooms = Column("RemoteSessions","Id").ToHashSet(StringComparer.Ordinal);
            if (Column("MessageRepeats","MessageId").Concat(Column("Reactions","MessageId")).Any(id => !messages.Contains(id))
                || Column("RoomMessages","SessionId").Any(id => !rooms.Contains(id)))
                throw new InvalidDataException("Invalid message or session reference.");
        }

        public void ApplyStyle(AppSettings target)
        {
            var a=_package.Appearance;
            if(a.Theme is "Light" or "Dark" or "System") target.Theme=a.Theme;
            target.ChatFontSize=Math.Clamp(a.ChatFontSize,11,24);
            target.CompactChatList=a.CompactChatList;
            target.CompactLayout=a.CompactLayout;
            target.UseMetricUnits=a.UseMetricUnits;
            target.AdvancedMode=a.AdvancedMode;
            target.UseTwentyFourHourTime=a.UseTwentyFourHourTime;
            target.BubbleSpacing=Math.Clamp(a.BubbleSpacing,0,20);
            target.StartOnHome=a.StartOnHome;
        }

        public void Restore(AppDatabase target,bool replace)
        {
            using var db=target.Open();
            using var tx=db.BeginTransaction();
            // Older versions could forget the radio but leave its quick replies. Recover only
            // that orphan, inside the restore transaction. An existing radio still needs consent.
            if (!replace)
            {
                using var cleanup = db.CreateCommand();
                cleanup.Transaction = tx;
                cleanup.CommandText = """
                    DELETE FROM ChatQuickReplies WHERE RadioId=@radio
                      AND NOT EXISTS (SELECT 1 FROM Radios WHERE Id=@radio)
                    """;
                cleanup.Parameters.AddWithValue("@radio", Radio);
                cleanup.ExecuteNonQuery();
            }
            if(replace)
            {
                foreach(var name in Tables.Reverse().Where(t=>t!="Radios"))
                {
                    using var remove=db.CreateCommand();
                    remove.Transaction=tx;
                    remove.CommandText=$"DELETE FROM {name} WHERE {Filter(name)}";
                    remove.Parameters.AddWithValue("@radio",Radio);
                    remove.ExecuteNonQuery();
                }
            }
            foreach(var name in Tables)
            {
                var shape=Shape(db,tx,name);
                var sheet=_package.Data[name];
                var names=shape.Select(c=>c.Name).ToArray();
                if(!names.SequenceEqual(sheet.Columns)) throw new InvalidDataException("Transfer versions differ.");
                using var add=db.CreateCommand();
                add.Transaction=tx;
                var sql=string.Join(",",names.Select(n=>"@"+n));
                add.CommandText=$"INSERT INTO {name} ({string.Join(",",names)}) VALUES ({sql})";
                if(name=="Radios" && replace) add.CommandText+=" ON CONFLICT(Id) DO NOTHING";
                foreach(var f in shape) add.Parameters.AddWithValue("@"+f.Name,DBNull.Value);
                foreach(var record in sheet.Rows)
                {
                    if(record.Length!=shape.Length) throw new InvalidDataException();
                    for(int i=0;i<shape.Length;i++)
                    {
                        var (column,blob)=shape[i];
                        object value=record[i] switch
                        {
                            null => DBNull.Value,
                            JsonElement element when blob => element.GetBytesFromBase64(),
                            JsonElement { ValueKind:JsonValueKind.String } str => str.GetString()!,
                            JsonElement { ValueKind:JsonValueKind.Number } number when number.TryGetInt64(out var n)=>n,
                            JsonElement { ValueKind:JsonValueKind.Number } number=>number.GetDouble(),
                            _=>throw new InvalidDataException("Invalid record.")
                        };
                        if((column=="RadioId" || (name=="Radios" && column=="Id")) && !Equals(value,Radio))
                            throw new InvalidDataException("Unexpected radio in transfer.");
                        if(name=="Radios" && column=="PublicKey" && (value is not byte[] b || !Convert.ToHexString(b).Equals(Radio,StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidDataException("Radio identity mismatch.");
                        if(column=="Status" && value is long status && status is 0 or 1 or 5) value=4L;
                        add.Parameters[i].Value=value;
                    }
                    add.ExecuteNonQuery();
                }
            }
            using var check = db.CreateCommand();
            check.Transaction = tx;
            check.CommandText = """
                SELECT 1 FROM Messages m JOIN Contacts c ON c.Id=m.ContactId
                WHERE m.RadioId=@radio AND c.RadioId<>@radio
                UNION ALL
                SELECT 1 FROM Messages m JOIN Messages p ON p.Id=m.ReplyToId
                WHERE m.RadioId=@radio AND p.RadioId<>@radio
                LIMIT 1
                """;
            check.Parameters.AddWithValue("@radio", Radio);
            if (check.ExecuteScalar() != null) throw new InvalidDataException("Invalid contact or reply reference.");
            tx.Commit();
        }
    }

    public static Import Read(byte[] input,string password)
    {
        if(input.Length is <=Prefix or >Limit || !input.AsSpan(0,8).SequenceEqual(Header)) throw new InvalidDataException("Choose an XCAN transfer file.");
        var plain=new byte[input.Length-Prefix];
        try
        {
            using var aes=Key(password,input);
            aes.Decrypt(input.AsSpan(24,12),input.AsSpan(Prefix),input.AsSpan(36,16),plain,Header);
            return new Import(plain);
        }
        catch(CryptographicException){ throw new InvalidDataException("Incorrect passphrase or damaged transfer."); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}

public sealed partial class MeshApp
{
    public async Task RestoreLocalProfile(ProfileTransfer.Import import,bool replace)
    {
        await _connectLock.WaitAsync();
        try
        {
            if(IsConnected || Status is not (LinkStatus.Disconnected or LinkStatus.Failed) || Messages.ScreenLocked)
                throw new InvalidOperationException("Disconnect before importing.");
            await Task.Run(()=>import.Restore(Db,replace));
            SetOfflineRadio(import.Radio);
        }
        finally { _connectLock.Release(); }
    }
}
