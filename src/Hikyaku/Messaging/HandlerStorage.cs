using Hikyaku.Configuration;
using Hikyaku.Storage;

namespace Hikyaku.Messaging;

/// <summary>
/// Gives handlers an EF Core context on the outbox's connection and transaction, so their writes commit atomically
/// with the outbox record and the outgoing messages, see docs/design.md section 4.5.
/// </summary>
sealed class HandlerStorage(HikyakuSettings settings, StorageConnectionFactory storage)
{
    public HikyakuDbContext CreateDbContext(IMessageHandlerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var session = context.SynchronizedStorageSession.SqlPersistenceSession();
        return HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, session.Connection, session.Transaction, settings.Database.CommandTimeout);
    }
}
