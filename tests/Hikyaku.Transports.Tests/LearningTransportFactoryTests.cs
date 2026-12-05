using NUnit.Framework;

namespace Hikyaku.Transports.Tests;

public class LearningTransportFactoryTests
{
    string root = "";

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Combine(root, "src", "app", "bin"));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(root, recursive: true);

    [Test]
    public void Expands_environment_variables_in_the_connection_string()
    {
        Environment.SetEnvironmentVariable("HIKYAKU_TEST_LT", root);
        try
        {
            var path = LearningTransportFactory.FindStoragePath("%HIKYAKU_TEST_LT%/.learningtransport", root);

            Assert.That(path, Is.EqualTo($"{root}/.learningtransport"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HIKYAKU_TEST_LT", null);
        }
    }

    [TestCase("Hikyaku.sln")]
    [TestCase("Hikyaku.slnx")]
    public void Uses_the_folder_with_the_solution_file_when_empty(string solutionFile)
    {
        File.WriteAllText(Path.Combine(root, solutionFile), "");

        var path = LearningTransportFactory.FindStoragePath("", Path.Combine(root, "src", "app", "bin"));

        Assert.That(path, Is.EqualTo(Path.Combine(root, ".learningtransport")));
    }

    [Test]
    public void Fails_when_empty_and_there_is_no_solution_file()
    {
        // The temp folder's ancestors don't contain solution files, as in a container
        var exception = Assert.Throws<TransportConfigurationException>(() =>
            LearningTransportFactory.FindStoragePath(null, Path.Combine(root, "src", "app", "bin")));

        Assert.That(exception.Message, Does.Contain("HIKYAKU_CONNECTIONSTRING"));
    }
}
