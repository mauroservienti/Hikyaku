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
        ["Hikyaku:ServiceControl:Url"] = "https://servicecontrol.example.com",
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
            Assert.That(settings.Authentication.Source, Is.EqualTo(AuthenticationSource.ServiceControl));
            Assert.That(settings.Authentication.RequireHttpsMetadata, Is.True);
            Assert.That(settings.Authentication.RoleBasedAuthorizationEnabled, Is.False);
            Assert.That(settings.Authentication.RolesClaim, Is.EqualTo("roles"));
            Assert.That(settings.Authentication.SubjectIdClaim, Is.EqualTo("sub"));
            Assert.That(settings.Authentication.SubjectNameClaim, Is.EqualTo("preferred_username"));
            Assert.That(settings.AuditLog.Retention, Is.EqualTo(TimeSpan.FromDays(365)));
            Assert.That(settings.AuditLog.CleanupEnabled, Is.True);
            Assert.That(settings.SubjectState.Retention, Is.EqualTo(TimeSpan.FromDays(45)));
            Assert.That(settings.DeliveryLog.Retention, Is.EqualTo(TimeSpan.FromDays(30)));
            Assert.That(settings.Cleanup.Interval, Is.EqualTo(TimeSpan.FromHours(1)));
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
    [TestCase("Hikyaku:SubjectState:Retention", "00:30:00")]
    [TestCase("Hikyaku:DeliveryLog:Retention", "00:30:00")]
    [TestCase("Hikyaku:Cleanup:Interval", "00:00:10")]
    public void Rejects_out_of_range_values(string key, string value)
    {
        var values = new Dictionary<string, string?>(Minimal) { [key] = value };

        Assert.Throws<OptionsValidationException>(() => Load(values));
    }

    [Test]
    public void Parses_allowed_networks_separated_by_commas_or_semicolons()
    {
        var values = new Dictionary<string, string?>(Minimal) { ["Hikyaku:Outbound:AllowedNetworks"] = "10.20.0.0/16, 192.168.1.0/24;fd00:1234::/48" };

        var options = Load(values).Outbound.ToOptions();

        Assert.That(options.AllowedNetworks.Select(network => network.ToString()), Is.EqualTo(new[] { "10.20.0.0/16", "192.168.1.0/24", "fd00:1234::/48" }));
    }

    [Test]
    public void Rejects_invalid_allowed_networks()
    {
        var values = new Dictionary<string, string?>(Minimal) { ["Hikyaku:Outbound:AllowedNetworks"] = "10.20.0.0/16,intranet" };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain("intranet"));
    }

    [TestCase(null, "api://hikyaku", "false", "Authority")]
    [TestCase("https://idp.example.com", null, "true", "Audience")]
    [TestCase("http://idp.example.com", "api://hikyaku", "true", "HTTPS")]
    public void Validates_the_explicit_identity_provider(string? authority, string? audience, string requireHttpsMetadata, string error)
    {
        var values = new Dictionary<string, string?>(Minimal)
        {
            ["Hikyaku:Authentication:Source"] = "Explicit",
            ["Hikyaku:Authentication:Authority"] = authority,
            ["Hikyaku:Authentication:Audience"] = audience,
            ["Hikyaku:Authentication:RequireHttpsMetadata"] = requireHttpsMetadata,
        };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain(error));
    }

    [Test]
    public void Allows_an_HTTP_authority_when_HTTPS_metadata_is_not_required()
    {
        var values = new Dictionary<string, string?>(Minimal)
        {
            ["Hikyaku:Authentication:Source"] = "Explicit",
            ["Hikyaku:Authentication:Authority"] = "http://localhost:8080/realms/hikyaku",
            ["Hikyaku:Authentication:Audience"] = "hikyaku",
            ["Hikyaku:Authentication:RequireHttpsMetadata"] = "false",
        };

        Assert.That(Load(values).Authentication.Authority, Is.EqualTo(new Uri("http://localhost:8080/realms/hikyaku")));
    }

    [TestCase(null, "true", "is required")]
    [TestCase("http://servicecontrol.example.com", "true", "HTTPS")]
    public void Validates_the_ServiceControl_URL_when_the_identity_provider_comes_from_it(string? url, string requireHttpsMetadata, string error)
    {
        var values = new Dictionary<string, string?>(Minimal)
        {
            ["Hikyaku:ServiceControl:Url"] = url,
            ["Hikyaku:Authentication:RequireHttpsMetadata"] = requireHttpsMetadata,
        };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain("ServiceControl:Url").And.Contain(error));
    }

    [Test]
    public void Refuses_API_scopes_that_are_not_a_JSON_array()
    {
        var values = new Dictionary<string, string?>(Minimal) { ["Hikyaku:Authentication:Spa:ApiScopes"] = """["api://hikyaku/api.access",""" };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain("Spa:ApiScopes"));
    }

    [Test]
    public void Refuses_a_pinned_authority_without_HTTPS()
    {
        var values = new Dictionary<string, string?>(Minimal) { ["Hikyaku:Authentication:Authority"] = "http://idp.example.com" };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain("Authority must use HTTPS"));
    }

    [Test]
    public void Refuses_role_based_authorization_without_authentication()
    {
        var values = new Dictionary<string, string?>(Minimal)
        {
            ["Hikyaku:Authentication:Enabled"] = "false",
            ["Hikyaku:Authentication:RoleBasedAuthorizationEnabled"] = "true",
        };

        var exception = Assert.Throws<OptionsValidationException>(() => Load(values));

        Assert.That(exception.Message, Does.Contain("RoleBasedAuthorizationEnabled"));
    }

    [Test]
    public void Needs_no_identity_provider_while_authentication_is_disabled()
    {
        var values = new Dictionary<string, string?>(Minimal)
        {
            ["Hikyaku:Authentication:Enabled"] = "false",
            ["Hikyaku:Authentication:Source"] = "Explicit",
        };

        Assert.DoesNotThrow(() => Load(values));
    }

    static HikyakuSettings Load(Dictionary<string, string?> values) =>
        HikyakuConfiguration.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
}
