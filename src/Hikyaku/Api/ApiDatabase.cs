using System.Data.Common;
using Hikyaku.Configuration;
using Hikyaku.Storage;

namespace Hikyaku.Api;

/// <summary>
/// The database context of one API request, on a connection of its own. Message handlers never use it: their writes
/// go through <see cref="Messaging.HandlerStorage"/>, so they commit with the outbox.
/// </summary>
sealed class ApiDatabase(HikyakuSettings settings, StorageConnectionFactory storage) : IAsyncDisposable
{
    DbConnection? connection;
    HikyakuDbContext? context;

    public HikyakuDbContext Context
    {
        get
        {
            if (context is null)
            {
                connection = storage.CreateConnection();
                context = HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, connection, commandTimeout: settings.Database.CommandTimeout);
            }

            return context;
        }
    }

    public async ValueTask DisposeAsync()
    {
        // The context doesn't own the connection, so both are disposed here
        if (context is not null)
        {
            await context.DisposeAsync().ConfigureAwait(false);
        }

        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
