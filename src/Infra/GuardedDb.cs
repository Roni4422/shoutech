// Central license write enforcement at the ADO.NET layer
// (shared-critical slice E). These global aliases substitute
// guarded SQLite connection/command types for the provider types
// in every file of this project and of the desktop app project
// (which declares the same aliases), so existing repository and
// window save paths are covered without per-window edits.
// NpgsqlConnection is sealed, so PostgreSQL constructions call
// GuardedPgConnection explicitly instead of an alias; the three
// files using provider-concrete PG commands
// (Auth/Company/Permissions) keep the real type and call
// WriteGate explicitly at their public write entries.
global using SqliteConnection = ShouTech.Infrastructure.GuardedSqliteConnection;
global using SqliteCommand = ShouTech.Infrastructure.GuardedSqliteCommand;

using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Data.Common;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>SQLite connection whose commands pass the license
/// write gate before executing (see <see cref="WriteGate"/>).</summary>
public sealed class GuardedSqliteConnection : Microsoft.Data.Sqlite.SqliteConnection
{
    // SQLite3 Multiple Ciphers engine (MIT, stage 5): the bundle
    // must be initialised once before the first connection opens.
    // This guarded type is the central choke point — the global
    // alias routes every app/infra SqliteConnection through here.
    static GuardedSqliteConnection() => SQLitePCL.Batteries_V2.Init();

    public GuardedSqliteConnection()
    {
    }

    public GuardedSqliteConnection(string? connectionString)
        : base(connectionString)
    {
    }

    protected override DbCommand CreateDbCommand()
        => new GuardedSqliteCommand(string.Empty, this);

    public new GuardedSqliteCommand CreateCommand()
        => new(string.Empty, this);
}

/// <summary>SQLite command that refuses business writes in
/// read-only license state before executing.</summary>
public sealed class GuardedSqliteCommand : Microsoft.Data.Sqlite.SqliteCommand
{
    public GuardedSqliteCommand()
    {
    }

    public GuardedSqliteCommand(string commandText)
        : base(commandText)
    {
    }

    public GuardedSqliteCommand(string commandText, Microsoft.Data.Sqlite.SqliteConnection connection)
        : base(commandText, connection)
    {
    }

    public GuardedSqliteCommand(
        string commandText,
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction? transaction)
        : base(commandText, connection, transaction)
    {
    }

    public override int ExecuteNonQuery()
    {
        WriteGate.EnsureSql(CommandText);
        return base.ExecuteNonQuery();
    }

    public override object? ExecuteScalar()
    {
        WriteGate.EnsureSql(CommandText);
        return base.ExecuteScalar();
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        WriteGate.EnsureSql(CommandText);
        return base.ExecuteDbDataReader(behavior);
    }

    public override Microsoft.Data.Sqlite.SqliteDataReader ExecuteReader()
    {
        WriteGate.EnsureSql(CommandText);
        return base.ExecuteReader();
    }

    public override Microsoft.Data.Sqlite.SqliteDataReader ExecuteReader(CommandBehavior behavior)
    {
        WriteGate.EnsureSql(CommandText);
        return base.ExecuteReader(behavior);
    }

    public override Task<Microsoft.Data.Sqlite.SqliteDataReader> ExecuteReaderAsync(
        CancellationToken cancellationToken = default)
    {
        WriteGate.EnsureSql(CommandText);
        return base.ExecuteReaderAsync(cancellationToken);
    }

    public override Task<Microsoft.Data.Sqlite.SqliteDataReader> ExecuteReaderAsync(
        CommandBehavior behavior, CancellationToken cancellationToken = default)
    {
        WriteGate.EnsureSql(CommandText);
        return base.ExecuteReaderAsync(behavior, cancellationToken);
    }
    // ExecuteNonQueryAsync / ExecuteScalarAsync are not overridden
    // by SqliteCommand; the DbCommand defaults run the sync
    // methods above, so the gate still applies.
}

/// <summary>
/// PostgreSQL connection wrapper (NpgsqlConnection is sealed, so
/// delegation replaces subclassing). Commands created from it pass
/// the license write gate before executing.
/// </summary>
public sealed class GuardedPgConnection : DbConnection
{
    private readonly Npgsql.NpgsqlConnection _inner;

    public GuardedPgConnection()
        => _inner = new Npgsql.NpgsqlConnection();

    public GuardedPgConnection(string? connectionString)
        => _inner = new Npgsql.NpgsqlConnection(WithUtcSession(connectionString));

    /// <summary>Every PostgreSQL session runs in UTC (Man
    /// 2026-12-25: date/time/UTC are the same everywhere).
    /// timestamptz stores an instant, but text conversion and
    /// now()::text defaults follow the session zone; pinning it
    /// to UTC makes PostgreSQL produce the same stored/displayed
    /// text as SQLite CURRENT_TIMESTAMP for the same instant,
    /// whatever the server or device zone is. Business dates stay
    /// calendar dates in the company zone (AppClock).</summary>
    public static string? WithUtcSession(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return connectionString;
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        var options = builder.Options ?? string.Empty;
        if (!options.Contains("timezone", StringComparison.OrdinalIgnoreCase))
            builder.Options = (options + " -c timezone=UTC").Trim();
        return builder.ToString();
    }

    internal Npgsql.NpgsqlConnection Inner => _inner;

    [AllowNull]
    public override string ConnectionString
    {
        get => _inner.ConnectionString;
        set => _inner.ConnectionString = WithUtcSession(value) ?? string.Empty;
    }

    public override string Database => _inner.Database;
    public override string DataSource => _inner.DataSource;
    public override string ServerVersion => _inner.ServerVersion;
    public override ConnectionState State => _inner.State;

    public override void ChangeDatabase(string databaseName)
        => _inner.ChangeDatabase(databaseName);

    public override void Close() => _inner.Close();
    public override void Open() => _inner.Open();

    public override Task OpenAsync(CancellationToken cancellationToken)
        => _inner.OpenAsync(cancellationToken);

    public override Task CloseAsync() => _inner.CloseAsync();

    protected override DbCommand CreateDbCommand()
        => new GuardedDbCommand(_inner.CreateCommand(), this);

    public new GuardedDbCommand CreateCommand()
        => new(_inner.CreateCommand(), this);

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        => new GuardedDbTransaction(_inner.BeginTransaction(isolationLevel), this);

    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(
        IsolationLevel isolationLevel, CancellationToken cancellationToken)
        => new GuardedDbTransaction(
            await _inner.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false),
            this);

    public override DataTable GetSchema() => _inner.GetSchema();
    public override DataTable GetSchema(string collectionName) => _inner.GetSchema(collectionName);

    public override DataTable GetSchema(string collectionName, string?[] restrictionValues)
        => _inner.GetSchema(collectionName, restrictionValues);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Delegating command that refuses business writes in
/// read-only license state before executing.</summary>
public sealed class GuardedDbCommand : DbCommand
{
    private readonly DbCommand _inner;
    private GuardedPgConnection? _owner;

    internal GuardedDbCommand(DbCommand inner, GuardedPgConnection owner)
    {
        _inner = inner;
        _owner = owner;
    }

    [AllowNull]
    public override string CommandText
    {
        get => _inner.CommandText;
        set => _inner.CommandText = value ?? string.Empty;
    }

    public override int CommandTimeout
    {
        get => _inner.CommandTimeout;
        set => _inner.CommandTimeout = value;
    }

    public override CommandType CommandType
    {
        get => _inner.CommandType;
        set => _inner.CommandType = value;
    }

    public override bool DesignTimeVisible
    {
        get => _inner.DesignTimeVisible;
        set => _inner.DesignTimeVisible = value;
    }

    public override UpdateRowSource UpdatedRowSource
    {
        get => _inner.UpdatedRowSource;
        set => _inner.UpdatedRowSource = value;
    }

    protected override DbConnection? DbConnection
    {
        get => _owner;
        set
        {
            _owner = value as GuardedPgConnection;
            _inner.Connection = value switch
            {
                GuardedPgConnection guarded => guarded.Inner,
                _ => value,
            };
        }
    }

    protected override DbParameterCollection DbParameterCollection => _inner.Parameters;

    protected override DbTransaction? DbTransaction
    {
        get => _inner.Transaction is { } tx && _owner is not null
            ? new GuardedDbTransaction(tx, _owner)
            : _inner.Transaction;
        set => _inner.Transaction = value switch
        {
            GuardedDbTransaction guarded => guarded.Inner,
            _ => value,
        };
    }

    public override void Cancel() => _inner.Cancel();
    public override void Prepare() => _inner.Prepare();

    protected override DbParameter CreateDbParameter() => _inner.CreateParameter();

    public override int ExecuteNonQuery()
    {
        WriteGate.EnsureSql(CommandText);
        return _inner.ExecuteNonQuery();
    }

    public override object? ExecuteScalar()
    {
        WriteGate.EnsureSql(CommandText);
        return _inner.ExecuteScalar();
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        WriteGate.EnsureSql(CommandText);
        return _inner.ExecuteReader(behavior);
    }

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        WriteGate.EnsureSql(CommandText);
        return await _inner.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        WriteGate.EnsureSql(CommandText);
        return await _inner.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(
        CommandBehavior behavior, CancellationToken cancellationToken)
    {
        WriteGate.EnsureSql(CommandText);
        return await _inner.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Delegating transaction for <see cref="GuardedPgConnection"/>.</summary>
public sealed class GuardedDbTransaction : DbTransaction
{
    private readonly DbTransaction _inner;
    private readonly GuardedPgConnection _owner;

    internal GuardedDbTransaction(DbTransaction inner, GuardedPgConnection owner)
    {
        _inner = inner;
        _owner = owner;
    }

    internal DbTransaction Inner => _inner;

    public override IsolationLevel IsolationLevel => _inner.IsolationLevel;

    protected override DbConnection? DbConnection => _owner;

    public override void Commit() => _inner.Commit();
    public override void Rollback() => _inner.Rollback();

    public override Task CommitAsync(CancellationToken cancellationToken = default)
        => _inner.CommitAsync(cancellationToken);

    public override Task RollbackAsync(CancellationToken cancellationToken = default)
        => _inner.RollbackAsync(cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
