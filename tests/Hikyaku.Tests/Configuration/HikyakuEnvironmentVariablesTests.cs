using Hikyaku.Configuration;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Hikyaku.Tests.Configuration;

public class HikyakuEnvironmentVariablesTests
{
    [Test]
    public void Maps_single_underscores_to_sections()
    {
        var configuration = Build(new()
        {
            ["HIKYAKU_TRANSPORTTYPE"] = "LearningTransport",
            ["HIKYAKU_DATABASE_CONNECTIONSTRING"] = "Host=db",
            ["OTHER_SETTING"] = "ignored",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(configuration["Hikyaku:TransportType"], Is.EqualTo("LearningTransport"));
            Assert.That(configuration["Hikyaku:Database:ConnectionString"], Is.EqualTo("Host=db"));
            Assert.That(configuration["Other:Setting"], Is.Null);
        }
    }

    [Test]
    public void Reads_file_suffixed_variables_from_the_file()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "Host=db;Password=secret\n");

            var configuration = Build(new() { ["HIKYAKU_DATABASE_CONNECTIONSTRING_FILE"] = path });

            Assert.That(configuration["Hikyaku:Database:ConnectionString"], Is.EqualTo("Host=db;Password=secret"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Fails_when_both_the_value_and_the_file_are_set()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(new()
        {
            ["HIKYAKU_CONNECTIONSTRING"] = "host=rabbit",
            ["HIKYAKU_CONNECTIONSTRING_FILE"] = "/run/secrets/transport",
        }));

        Assert.That(exception.Message, Does.Contain("HIKYAKU_CONNECTIONSTRING_FILE"));
    }

    [Test]
    public void Fails_when_the_file_is_missing()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Build(new() { ["HIKYAKU_CONNECTIONSTRING_FILE"] = "/does/not/exist" }));

        Assert.That(exception.Message, Does.Contain("/does/not/exist"));
    }

    static IConfigurationRoot Build(Dictionary<string, string> variables) =>
        new ConfigurationBuilder().Add(new HikyakuEnvironmentVariablesSource(variables)).Build();
}
