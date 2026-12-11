using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>One reserved position in an audit hash chain (migration 179):
/// the sequence and previous hash the next row must link to, plus the
/// writer-stamped UTC instant that becomes part of the hashed content.</summary>
public sealed record AuditChainStamp(long Seq, string PrevHash, DateTimeOffset At)
{
    public string AtText => AuditChain.FormatAt(At);
}

/// <summary>Outcome of verifying one audit stream. LegacyRows are the
/// pre-179 rows with no chain columns: reported, never counted as proven.
/// FirstBrokenSeq/Reason name the first defect found, if any.</summary>
public sealed record AuditChainResult(
    string Stream, bool Ok, long ChainedRows, long LegacyRows,
    long HeadSeq, long? FirstBrokenSeq, string? Reason);

/// <summary>
/// Tamper-evident hash chain over the two audit logs (migration 179,
/// friend-review: "no hash chain against tampering"). Benchmarks:
/// Business Central keeps an immutable GL plus approval-entry history
/// and a configurable change log; ERPNext tracks document versions
/// (tamper-evident, prunable, not chained); Odoo chatter tracks chosen
/// fields and dies with the record. ShouTech's own design chains BOTH
/// audit streams (SEC = security_audit_log, DOC = sau_document_events):
/// every writer reserves the next sequence under the audit_chain_head
/// row lock inside its own transaction, hashes the canonical row
/// content with the previous row's hash (SHA-256, length-prefixed
/// fields so no field-boundary ambiguity), inserts the row and advances
/// the head — all atomically. Editing a row breaks its hash, deleting
/// a middle row breaks the link, truncating the tail breaks the head
/// comparison, and a forked insert is refused by the unique indexes on
/// chain_seq/prev_hash/row_hash. A database that predates 179 (no chain
/// columns) keeps the old insert shape: Begin returns null and the
/// caller writes a legacy row, exactly as before.
/// </summary>
public static class AuditChain
{
    public const string StreamSecurity = "SEC";
    public const string StreamDocument = "DOC";
    public const string Genesis =
        "0000000000000000000000000000000000000000000000000000000000000000";

    private static string TableOf(string stream) => stream switch
    {
        StreamSecurity => "security_audit_log",
        StreamDocument => "sau_document_events",
        _ => throw new ArgumentOutOfRangeException(nameof(stream), stream, "Unknown audit stream.")
    };

    /// <summary>True when the chain schema (179) is present for the stream.</summary>
    public static bool Available(DbConnection connection, DbTransaction? transaction, string provider, string stream)
        => PartyLedger.ColumnExists(connection, transaction, provider, TableOf(stream), "chain_seq")
           && PartyLedger.TableExists(connection, transaction, provider, "audit_chain_head");

    /// <summary>Reserves the next chain position, locking the head row
    /// for the caller's transaction (PostgreSQL FOR UPDATE; SQLite takes
    /// the write lock by touching the head row). Returns null on a
    /// pre-179 database so the caller falls back to the legacy insert.</summary>
    public static AuditChainStamp? Begin(
        DbConnection connection, DbTransaction? transaction, string provider, string stream)
    {
        if (!Available(connection, transaction, provider, stream))
            return null;
        EnsureHead(connection, transaction, provider, stream);
        if (!PartyLedger.IsPostgres(provider))
            Exec(connection, transaction,
                "UPDATE audit_chain_head SET updated_at = updated_at WHERE stream = @stream", stream);
        using var command = Cmd(connection, transaction,
            PartyLedger.IsPostgres(provider)
                ? "SELECT last_seq, last_hash FROM audit_chain_head WHERE stream = @stream FOR UPDATE"
                : "SELECT last_seq, last_hash FROM audit_chain_head WHERE stream = @stream");
        Add(command, "@stream", stream);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw Broken(stream, "audit_chain_head row is missing");
        var seq = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
        var hash = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? Genesis;
        return new AuditChainStamp(seq + 1, hash, NowMicro());
    }

    public static async Task<AuditChainStamp?> BeginAsync(
        DbConnection connection, DbTransaction? transaction, string provider, string stream,
        CancellationToken cancellationToken = default)
    {
        if (!Available(connection, transaction, provider, stream))
            return null;
        EnsureHead(connection, transaction, provider, stream);
        if (!PartyLedger.IsPostgres(provider))
            Exec(connection, transaction,
                "UPDATE audit_chain_head SET updated_at = updated_at WHERE stream = @stream", stream);
        await using var command = Cmd(connection, transaction,
            PartyLedger.IsPostgres(provider)
                ? "SELECT last_seq, last_hash FROM audit_chain_head WHERE stream = @stream FOR UPDATE"
                : "SELECT last_seq, last_hash FROM audit_chain_head WHERE stream = @stream");
        Add(command, "@stream", stream);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw Broken(stream, "audit_chain_head row is missing");
        var seq = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
        var hash = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? Genesis;
        return new AuditChainStamp(seq + 1, hash, NowMicro());
    }

    /// <summary>Canonical row hash. Field order is the stream's stored
    /// column order (see Verify); writers pass exactly the values they
    /// insert, normalized the same way Verify reads them back.</summary>
    public static string Hash(string stream, AuditChainStamp stamp, params string?[] fields)
    {
        var builder = new StringBuilder();
        Append(builder, "shoutech-audit-chain-v1");
        Append(builder, stream);
        Append(builder, stamp.Seq.ToString(CultureInfo.InvariantCulture));
        Append(builder, stamp.PrevHash);
        Append(builder, stamp.AtText);
        foreach (var field in fields)
            Append(builder, CanonicalField(field));
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
    }

    /// <summary>Advances the head to the just-inserted row. Must affect
    /// exactly the reserved position; anything else means a concurrent
    /// writer or tampering and the caller's transaction must roll back.</summary>
    public static void Advance(
        DbConnection connection, DbTransaction? transaction, string provider,
        string stream, AuditChainStamp stamp, string rowHash)
    {
        using var command = Cmd(connection, transaction, AdvanceSql(provider));
        BindAdvance(command, stream, stamp, rowHash);
        if (command.ExecuteNonQuery() != 1)
            throw Broken(stream, $"chain head did not advance to seq {stamp.Seq}");
    }

    public static async Task AdvanceAsync(
        DbConnection connection, DbTransaction? transaction, string provider,
        string stream, AuditChainStamp stamp, string rowHash,
        CancellationToken cancellationToken = default)
    {
        await using var command = Cmd(connection, transaction, AdvanceSql(provider));
        BindAdvance(command, stream, stamp, rowHash);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw Broken(stream, $"chain head did not advance to seq {stamp.Seq}");
    }

    private static string AdvanceSql(string provider) => PartyLedger.IsPostgres(provider)
        ? "UPDATE audit_chain_head SET last_seq = @seq, last_hash = @hash, updated_at = now() WHERE stream = @stream AND last_seq = @prevSeq"
        : "UPDATE audit_chain_head SET last_seq = @seq, last_hash = @hash, updated_at = CURRENT_TIMESTAMP WHERE stream = @stream AND last_seq = @prevSeq";

    private static void BindAdvance(DbCommand command, string stream, AuditChainStamp stamp, string rowHash)
    {
        Add(command, "@seq", stamp.Seq);
        Add(command, "@hash", rowHash);
        Add(command, "@stream", stream);
        Add(command, "@prevSeq", stamp.Seq - 1);
    }

    /// <summary>Recomputes the whole stream: sequence contiguity from 1,
    /// prev-hash linkage, per-row hash over stored content, head
    /// agreement (tail truncation), and no unchained row written after
    /// the chain started. Read-only; safe to run any time.</summary>
    public static AuditChainResult Verify(DbConnection connection, string provider, string stream)
    {
        var table = TableOf(stream);
        if (!Available(connection, null, provider, stream))
            return new AuditChainResult(stream, false, 0, 0, 0, null,
                "chain schema (migration 179) is not present");

        long headSeq;
        string headHash;
        using (var head = Cmd(connection, null,
                   "SELECT last_seq, last_hash FROM audit_chain_head WHERE stream = @stream"))
        {
            Add(head, "@stream", stream);
            using var reader = head.ExecuteReader();
            if (!reader.Read())
                return new AuditChainResult(stream, false, 0, 0, 0, null,
                    "audit_chain_head row is missing");
            headSeq = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            headHash = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? Genesis;
        }

        var fieldsSql = stream == StreamSecurity
            ? "company_id, user_id, username, event_type, details, occurred_at"
            : "event_id, company_id, doc_side, doc_kind, doc_id, doc_no, event_type, actor, details, created_at";
        var fieldCount = stream == StreamSecurity ? 6 : 10;
        var atIndex = fieldCount - 1;

        long chained = 0, legacy = 0;
        long expectedSeq = 1;
        var expectedPrev = Genesis;
        DateTimeOffset? firstChainedAt = null;
        long? firstBroken = null;
        string? reason = null;

        using (var command = Cmd(connection, null,
                   $"SELECT chain_seq, prev_hash, row_hash, {fieldsSql} FROM {table} " +
                   "WHERE chain_seq IS NOT NULL ORDER BY chain_seq"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                chained++;
                var seq = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                var prev = Text(reader, 1);
                var rowHash = Text(reader, 2);
                var at = ParseAt(reader.GetValue(3 + atIndex));
                firstChainedAt ??= at;
                if (firstBroken is null)
                {
                    if (seq != expectedSeq)
                    { firstBroken = seq; reason = $"sequence gap: expected {expectedSeq}, found {seq}"; }
                    else if (!string.Equals(prev, expectedPrev, StringComparison.Ordinal))
                    { firstBroken = seq; reason = "prev_hash does not link to the previous row"; }
                    else if (at is null)
                    { firstBroken = seq; reason = "timestamp is unreadable"; }
                    else
                    {
                        var fields = new string?[fieldCount - 1];
                        for (var i = 0; i < fields.Length; i++)
                            fields[i] = NormalizeField(reader.GetValue(3 + i));
                        var recomputed = Hash(stream,
                            new AuditChainStamp(seq, prev!, at.Value), fields);
                        if (!string.Equals(recomputed, rowHash, StringComparison.Ordinal))
                        { firstBroken = seq; reason = "row content does not match its hash (edited row)"; }
                    }
                }
                expectedSeq = seq + 1;
                expectedPrev = rowHash ?? Genesis;
            }
        }

        using (var command = Cmd(connection, null,
                   $"SELECT COUNT(*) FROM {table} WHERE chain_seq IS NULL"))
        {
            legacy = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        if (firstBroken is null && firstChainedAt is not null)
        {
            // An unchained row stamped after the chain started is a
            // writer that bypassed the chain (or a forged legacy row).
            var atColumn = stream == StreamSecurity ? "occurred_at" : "created_at";
            using var command = Cmd(connection, null,
                PartyLedger.IsPostgres(provider)
                    ? $"SELECT COUNT(*) FROM {table} WHERE chain_seq IS NULL AND {atColumn} > @first"
                    : $"SELECT COUNT(*) FROM {table} WHERE chain_seq IS NULL AND CAST({atColumn} AS TEXT) > @first");
            Add(command, "@first", PartyLedger.IsPostgres(provider)
                ? firstChainedAt.Value
                : FormatSqliteAt(firstChainedAt.Value));
            var late = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (late > 0)
                reason = $"{late} unchained row(s) written after the chain started";
        }
        if (firstBroken is null && reason is null)
        {
            if (headSeq != chained)
                reason = $"head seq {headSeq} != chained rows {chained} (tail truncated or head forged)";
            else if (!string.Equals(headHash, expectedPrev, StringComparison.Ordinal))
                reason = "head hash does not match the last chained row";
        }

        return new AuditChainResult(stream, reason is null && firstBroken is null,
            chained, legacy, headSeq, firstBroken, reason);
    }

    /// <summary>Canonical instant text hashed into every row:
    /// UTC, microsecond precision (PostgreSQL timestamptz resolution).</summary>
    public static string FormatAt(DateTimeOffset at)
        => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>SQLite storage text for the stamped instant (the
    /// CURRENT_TIMESTAMP shape existing readers already display/sort).</summary>
    public static string FormatSqliteAt(DateTimeOffset at)
        => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);

    /// <summary>Database parameter value for the stamped instant.</summary>
    public static object AtParameter(string provider, DateTimeOffset at)
        => PartyLedger.IsPostgres(provider) ? at : FormatSqliteAt(at);

    /// <summary>Normalizes an identity value the way Verify reads it:
    /// Guids lowercase "D", null/blank empty, anything else trimmed.</summary>
    public static string NormalizeId(object? value)
    {
        if (value is null or DBNull) return string.Empty;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
        return Guid.TryParse(text, out var guid) ? guid.ToString("D") : text;
    }

    private static string CanonicalField(string? field)
    {
        if (field is null) return string.Empty;
        return Guid.TryParse(field, out var guid) && field.Contains('-')
            ? guid.ToString("D") : field;
    }

    private static string? NormalizeField(object value)
    {
        if (value is null or DBNull) return null;
        if (value is Guid guid) return guid.ToString("D");
        var text = Convert.ToString(value, CultureInfo.InvariantCulture);
        // Identity columns come back as Guid on PostgreSQL and text on
        // SQLite; a stored Guid text must hash as the writer hashed it.
        return text is not null && Guid.TryParse(text, out var parsed) && text.Contains('-')
            ? parsed.ToString("D")
            : text;
    }

    private static DateTimeOffset? ParseAt(object value)
    {
        switch (value)
        {
            case DateTimeOffset dto: return TruncateMicro(dto.ToUniversalTime());
            case DateTime dt:
                return TruncateMicro(new DateTimeOffset(
                    DateTime.SpecifyKind(dt, DateTimeKind.Utc)));
            case string text:
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    return TruncateMicro(new DateTimeOffset(parsed));
                return null;
            default: return null;
        }
    }

    private static DateTimeOffset NowMicro() => TruncateMicro(DateTimeOffset.UtcNow);

    private static DateTimeOffset TruncateMicro(DateTimeOffset at)
        => new(at.Ticks - at.Ticks % 10, TimeSpan.Zero);

    private static void EnsureHead(DbConnection connection, DbTransaction? transaction, string provider, string stream)
    {
        var sql = PartyLedger.IsPostgres(provider)
            ? "INSERT INTO audit_chain_head(stream, last_seq, last_hash) VALUES (@stream, 0, @genesis) ON CONFLICT(stream) DO NOTHING"
            : "INSERT OR IGNORE INTO audit_chain_head(stream, last_seq, last_hash) VALUES (@stream, 0, @genesis)";
        using var command = Cmd(connection, transaction, sql);
        Add(command, "@stream", stream);
        Add(command, "@genesis", Genesis);
        command.ExecuteNonQuery();
    }

    private static AppError Broken(string stream, string detail)
        => new(ErrorCodes.AuditChainBroken, $"Audit chain {stream} is broken: {detail}.");

    private static string? Text(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? null
            : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static void Exec(DbConnection connection, DbTransaction? transaction, string sql, string stream)
    {
        using var command = Cmd(connection, transaction, sql);
        Add(command, "@stream", stream);
        command.ExecuteNonQuery();
    }

    private static DbCommand Cmd(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static void Append(StringBuilder builder, string value)
        => builder.Append(value.Length.ToString(CultureInfo.InvariantCulture))
                  .Append(':').Append(value).Append(';');
}
