using NServiceBus.Persistence.Sql;

// Only the two storage engines Hikyaku supports, see docs/design.md section 4.7
[assembly: SqlPersistenceSettings(MsSqlServerScripts = true, PostgreSqlScripts = true, MySqlScripts = false, OracleScripts = false)]
