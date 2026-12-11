using System.Data.Common;
using System.Globalization;

namespace ShouTech.Infrastructure;

/// <summary>
/// The ONE in-transaction security-audit writer for the infrastructure
/// layer (Microsoft-friend review item: audit unification). Sensitive
/// business changes and their durable audit row commit or roll back
/// together — there is no best-effort swallow on this path.
///
/// Why central: the previous per-repository inserts disagreed on the
/// identity columns. security_audit_log.company_id / user_id are uuid
/// on PostgreSQL and TEXT on SQLite, while callers hold a company CODE
/// (or Guid) and a username. Writing the code/username straight into
/// the uuid columns fails on PostgreSQL and rolls the whole business
/// transaction back. This writer resolves the company Guid from the
/// companies table by code or Guid, stores user_id only when the actor
/// key really is a Guid, and always keeps the human username.
///
/// Since migration 179 the row is also hash-chained (AuditChain, stream
/// SEC) inside the same transaction; a pre-179 database keeps the
/// legacy insert shape. A missing audit table (pre-migration fixture
/// databases) is the only tolerated skip; every other failure
/// propagates so the caller rolls back instead of committing an
/// unaudited sensitive change.
/// </summary>
public static class AuditTx
{
    public static async Task WriteAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string? companyKey, string? actor, string eventType, string? details,
        CancellationToken cancellationToken = default)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "security_audit_log"))
            return;

        var isPg = PartyLedger.IsPostgres(provider);
        var username = string.IsNullOrWhiteSpace(actor) ? "(unknown)" : actor.Trim();
        Guid? userGuid = Guid.TryParse(username, out var actorGuid) ? actorGuid : null;
        var companyGuid = await ResolveCompanyGuidAsync(
            connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);

        var stamp = await AuditChain.BeginAsync(
            connection, transaction, provider, AuditChain.StreamSecurity, cancellationToken)
            .ConfigureAwait(false);
        var rowHash = stamp is null ? null : AuditChain.Hash(
            AuditChain.StreamSecurity, stamp,
            AuditChain.NormalizeId(companyGuid), AuditChain.NormalizeId(userGuid),
            username, eventType, details);

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = stamp is null
            ? """
              INSERT INTO security_audit_log (company_id, user_id, username, event_type, details)
              VALUES (@company, @uid, @user, @event, @details)
              """
            : """
              INSERT INTO security_audit_log
                  (company_id, user_id, username, event_type, details,
                   occurred_at, chain_seq, prev_hash, row_hash)
              VALUES (@company, @uid, @user, @event, @details,
                      @at, @seq, @prev, @hash)
              """;
        Add(command, "@company", companyGuid is null
            ? DBNull.Value
            : isPg ? companyGuid.Value : companyGuid.Value.ToString("D"));
        Add(command, "@uid", userGuid is null
            ? DBNull.Value
            : isPg ? userGuid.Value : userGuid.Value.ToString("D"));
        Add(command, "@user", username);
        Add(command, "@event", eventType);
        Add(command, "@details", (object?)details ?? DBNull.Value);
        if (stamp is not null)
        {
            Add(command, "@at", AuditChain.AtParameter(provider, stamp.At));
            Add(command, "@seq", stamp.Seq);
            Add(command, "@prev", stamp.PrevHash);
            Add(command, "@hash", rowHash!);
        }
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (stamp is not null)
            await AuditChain.AdvanceAsync(connection, transaction, provider,
                AuditChain.StreamSecurity, stamp, rowHash!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Synchronous form for the sync infrastructure services
    /// (WarrantyService / BatchSerialService shape). Same hash-chained
    /// row, same transaction, no sync-over-async.</summary>
    public static void Write(
        DbConnection connection, DbTransaction transaction, string provider,
        string? companyKey, string? actor, string eventType, string? details)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "security_audit_log"))
            return;

        var isPg = PartyLedger.IsPostgres(provider);
        var username = string.IsNullOrWhiteSpace(actor) ? "(unknown)" : actor.Trim();
        Guid? userGuid = Guid.TryParse(username, out var actorGuid) ? actorGuid : null;
        var companyGuid = ResolveCompanyGuid(connection, transaction, provider, companyKey);

        var stamp = AuditChain.Begin(
            connection, transaction, provider, AuditChain.StreamSecurity);
        var rowHash = stamp is null ? null : AuditChain.Hash(
            AuditChain.StreamSecurity, stamp,
            AuditChain.NormalizeId(companyGuid), AuditChain.NormalizeId(userGuid),
            username, eventType, details);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = stamp is null
            ? """
              INSERT INTO security_audit_log (company_id, user_id, username, event_type, details)
              VALUES (@company, @uid, @user, @event, @details)
              """
            : """
              INSERT INTO security_audit_log
                  (company_id, user_id, username, event_type, details,
                   occurred_at, chain_seq, prev_hash, row_hash)
              VALUES (@company, @uid, @user, @event, @details,
                      @at, @seq, @prev, @hash)
              """;
        Add(command, "@company", companyGuid is null
            ? DBNull.Value
            : isPg ? companyGuid.Value : companyGuid.Value.ToString("D"));
        Add(command, "@uid", userGuid is null
            ? DBNull.Value
            : isPg ? userGuid.Value : userGuid.Value.ToString("D"));
        Add(command, "@user", username);
        Add(command, "@event", eventType);
        Add(command, "@details", (object?)details ?? DBNull.Value);
        if (stamp is not null)
        {
            Add(command, "@at", AuditChain.AtParameter(provider, stamp.At));
            Add(command, "@seq", stamp.Seq);
            Add(command, "@prev", stamp.PrevHash);
            Add(command, "@hash", rowHash!);
        }
        command.ExecuteNonQuery();

        if (stamp is not null)
            AuditChain.Advance(connection, transaction, provider,
                AuditChain.StreamSecurity, stamp, rowHash!);
    }

    internal static Guid? ResolveCompanyGuid(
        DbConnection connection, DbTransaction? transaction, string provider,
        string? companyKey)
    {
        if (string.IsNullOrWhiteSpace(companyKey)
            || !PartyLedger.TableExists(connection, transaction, provider, "companies"))
            return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT company_id FROM companies WHERE company_code = @company OR CAST(company_id AS TEXT) = @company";
        Add(command, "@company", companyKey.Trim());
        var value = command.ExecuteScalar();
        if (value is null or DBNull) return null;
        return value is Guid guid
            ? guid
            : Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var parsed)
                ? parsed : null;
    }

    /// <summary>Company CODE or Guid text -> company Guid, or null when
    /// the key is blank/unknown or there is no companies table yet.</summary>
    internal static async Task<Guid?> ResolveCompanyGuidAsync(
        DbConnection connection, DbTransaction? transaction, string provider,
        string? companyKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyKey)
            || !PartyLedger.TableExists(connection, transaction, provider, "companies"))
            return null;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT company_id FROM companies WHERE company_code = @company OR CAST(company_id AS TEXT) = @company";
        Add(command, "@company", companyKey.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull) return null;
        return value is Guid guid
            ? guid
            : Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var parsed)
                ? parsed : null;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
