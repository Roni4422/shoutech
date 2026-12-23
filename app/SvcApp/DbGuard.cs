// Central license write enforcement at the ADO.NET layer
// (shared-critical slice E): substitute guarded SQLite
// connection/command types for the provider types in every file
// of the desktop app project, mirroring src/Infra/GuardedDb.cs.
// PostgreSQL constructions use GuardedPgConnection explicitly
// (NpgsqlConnection is sealed); Auth/Company/Permissions keep
// provider-concrete PG commands and call WriteGate at their
// public write entries.
global using SqliteConnection = ShouTech.Infrastructure.GuardedSqliteConnection;
global using SqliteCommand = ShouTech.Infrastructure.GuardedSqliteCommand;
