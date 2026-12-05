using NUnit.Framework;

namespace Hikyaku.Tests;

public class HostingModeParserTests
{
    [TestCase(new string[0], HostingMode.Run)]
    [TestCase(new[] { "--setup" }, HostingMode.Setup)]
    [TestCase(new[] { "--setup-and-run" }, HostingMode.SetupAndRun)]
    public void Parses_the_mode(string[] args, HostingMode expected) =>
        Assert.That(HostingModeParser.Parse(args).Mode, Is.EqualTo(expected));

    [Test]
    public void Passes_other_arguments_through() =>
        Assert.That(HostingModeParser.Parse(["--setup", "--urls", "http://+:8080"]).RemainingArgs, Is.EqualTo(["--urls", "http://+:8080"]));

    [Test]
    public void Refuses_both_setup_modes() =>
        Assert.Throws<ArgumentException>(() => HostingModeParser.Parse(["--setup", "--setup-and-run"]));
}
