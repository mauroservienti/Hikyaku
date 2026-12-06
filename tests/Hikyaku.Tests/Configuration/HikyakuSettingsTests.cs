using Hikyaku.Configuration;
using Hikyaku.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Hikyaku.Tests.Configuration;

public class HikyakuSettingsTests
{
    static readonly Dictionary<string, string?> Minimal = new()
    {
        ["Hikyaku:TransportType"] = "LearningTransport",
        ["Hikyaku:StorageType"] = "PostgreSQL",
        ["Hikyaku:Database:ConnectionString"] = "Host=db",
    };

    [Test]
    public void Applies_the_documented_defaults()
    {
        var settings = Load(Minimal);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.EndpointName, Is.EqualTo("Hikyaku"));
            Assert.That(settings.ErrorQueue, Is.EqualTo("hikyaku.error"));
            Assert.That(settings.ServiceControlErrorQueue, Is.EqualTo("error"));
            Assert.That(settings.MaximumConcurrencyLevel, Is.EqualTo(4));
            Assert.That(settings.IncludeLearningTransport, Is.False);
            Assert.That(settings.StorageType, Is.EqualTo(DatabaseEngine.PostgreSQL));
            Assert.That(settings.Database.Schema, Is.EqualTo("hikyaku"));
            Assert.That(settings.Database.CommandTimeout, Is.EqualTo(30));
            Assert.That(settings.Outbox.DeduplicationWindow, Is.EqualTo(TimeSpan.FromDays(7)));
            Assert.That(settings.Authentication.Enabled, Is.True);
            Assert.That(settings.AuditLog.Retention, Is.EqualTo(TimeSpan.FromDays(365)));
            Assert.That(settings.AuditLog.CleanupEnabled, Is.True);
        }
    }

    [TestCase("Hikyaku:TransportType")]
    [TestCase("Hikyaku:StorageType")]
    [TestCase("Hikyaku:Database:ConnectionString")]
    public void Requires(string key)
    {
        var values = new Dictionary<string, string?>(Minimal) { [key] = null };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain(key.Split(':')[^1]));
    }

    [TestCase("Hikyaku:MaximumConcurrencyLevel", "0")]
    [TestCase("Hikyaku:AuditLog:Retention", "00:30:00")]
    public void Rejects_out_of_range_values(string key, string value)
    {
        var values = new Dictionary<string, string?>(Minimal) { [key] = value };

        Assert.Throws<OptionsValidationException>(() => Load(values));
    }

    [Test]
    public void Parses_allowed_networks()
    {
        var values = new Dictionary<string, string?>(Minimal) { ["Hikyaku:Outbound:AllowedNetworks:0"] = "10.20.0.0/16" };

        var options = Load(values).Outbound.ToOptions();

        Assert.That(options.AllowedNetworks.Single().ToString(), Is.EqualTo("10.20.0.0/16"));
    }

    [Test]
    public void Rejects_invalid_allowed_networks()
    {
        var values = new Dictionary<string, string?>(Minimal) { ["Hikyaku:Outbound:AllowedNetworks:0"] = "intranet" };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain("intranet"));
    }

    static HikyakuSettings Load(Dictionary<string, string?> values) =>
        HikyakuConfiguration.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
}
