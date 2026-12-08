using NServiceBus.Transport.SqlServer;
using NUnit.Framework;

namespace Hikyaku.Transports.Tests;

/// <summary>ServiceControl's SQL Server name and options, see docs/design.md section 4.4.</summary>
public class SqlServerTransportFactoryTests
{
    const string ConnectionString = "Data Source=sql;Initial Catalog=nservicebus;User ID=hikyaku;Password=secret";

    [TestCase("SQLServer")]
    [TestCase("sqlserver")]
    [TestCase("NServiceBus.SqlServerTransport, NServiceBus.Transport.SQLServer")]
    [TestCase("ServiceControl.Transports.SQLServer.ServiceControlSQLServerTransport, ServiceControl.Transports.SQLServer")]
    public void Creates_SQL_Server_for_ServiceControls_names(string transportType)
    {
        var transport = Create(transportType, ConnectionString);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(transport.TransportTransactionMode, Is.EqualTo(TransportTransactionMode.ReceiveOnly));
            Assert.That(transport.ConnectionString, Is.EqualTo(ConnectionString).IgnoreCase);
            Assert.That(Parts(transport.Subscriptions.SubscriptionTableName), Is.EqualTo(("SubscriptionRouting", (string?)null, (string?)null)));
        }
    }

    [Test]
    public void Removes_ServiceControls_options_from_the_connection_string()
    {
        var transport = Create("SQLServer", ConnectionString + ";Queue Schema=queues;Subscriptions Table=Subs@[pub]@shared;QueueLengthQueryDelayInterval=500");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(transport.ConnectionString, Does.Not.Contain("Queue Schema").And.Not.Contain("Subscriptions").And.Not.Contain("QueueLength"));
            Assert.That(transport.DefaultSchema, Is.EqualTo("queues"));
            Assert.That(Parts(transport.Subscriptions.SubscriptionTableName), Is.EqualTo(("Subs", "pub", "shared")));
        }
    }

    [Test]
    public void Puts_the_subscription_table_in_the_queue_schema()
    {
        var transport = Create("SQLServer", ConnectionString + ";Queue Schema=queues");

        Assert.That(Parts(transport.Subscriptions.SubscriptionTableName), Is.EqualTo(("SubscriptionRouting", "queues", (string?)null)));
    }

    [Test]
    public void Defaults_the_subscription_table_schema_to_the_queue_schema()
    {
        var transport = Create("SQLServer", ConnectionString + ";Queue Schema=queues;Subscriptions Table=Subs");

        Assert.That(Parts(transport.Subscriptions.SubscriptionTableName), Is.EqualTo(("Subs", "queues", (string?)null)));
    }

    [TestCase("Subs", "Subs", null, null)]
    [TestCase("Subs@pub", "Subs", "pub", null)]
    [TestCase("Subs@pub@shared", "Subs", "pub", "shared")]
    [TestCase("Subs@[my@schema]@[cat]]alog]", "Subs", "my@schema", "cat]alog")]
    [TestCase("Subs@[]@shared", "Subs", null, "shared")]
    public void Parses_table_addresses_as_the_transport_does(string address, string table, string? schema, string? catalog)
    {
        Assert.That(SqlServerAddress.Parse(address), Is.EqualTo(new SqlServerAddress(table, schema, catalog)));
    }

    [TestCase(null)]
    [TestCase(" ")]
    public void Requires_a_connection_string(string? connectionString)
    {
        var exception = Assert.Throws<TransportConfigurationException>(() => Create("SQLServer", connectionString));

        Assert.That(exception.Message, Does.Contain("HIKYAKU_CONNECTIONSTRING"));
    }

    // The transport keeps the parts private, and qualifies them with its defaults only when the endpoint starts
    static (string? Table, string? Schema, string? Catalog) Parts(SubscriptionTableName name) =>
        (Field(name, "table"), Field(name, "schema"), Field(name, "catalog"));

    static string? Field(SubscriptionTableName name, string field) =>
        (string?)typeof(SubscriptionTableName).GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(name);

    static SqlServerTransport Create(string transportType, string? connectionString) =>
        (SqlServerTransport)TransportFactory.Create(new TransportOptions(transportType, connectionString, IncludeLearningTransport: false));
}
