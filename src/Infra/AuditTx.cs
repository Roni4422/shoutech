using System.Data.Common;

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
/// A missing audit table (pre-migration fixture databases) is the only
/// tolerated skip; every other failure propagates so the caller rolls
/// back instead of committing an unaudited sensitive change.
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
        object userId = Guid.TryParse(username, out var actorGuid)
            ? (isPg ? actorGuid : actorGuid.ToString("D"))
            : DBNull.Value;

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = PartyLedger.TableExists(connection, transaction, provider, "companies")
            ? """
              INSERT INTO security_audit_log (company_id, user_id, username, event_type, details)
              VALUES ((SELECT company_id FROM companies
                       WHERE company_code = @company OR CAST(company_id AS TEXT) = @company),
                      @uid, @user, @event, @details)
              """
            : """
              INSERT INTO security_audit_log (company_id, user_id, username, event_type, details)
              VALUES (NULL, @uid, @user, @event, @details)
              """;
        Add(command, "@company", (object?)companyKey?.Trim() ?? DBNull.Value);
        Add(command, "@uid", userId);
        Add(command, "@user", username);
        Add(command, "@event", eventType);
        Add(command, "@details", (object?)details ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
