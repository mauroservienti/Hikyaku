using NUnit.Framework;

namespace Hikyaku.Tests;

public class HostingModeParserTests
{
    [TestCase(new string[0], HostingMode.Run)]
    [TestCase(new[] { "--setup" }, HostingMode.Setup)]
    [TestCase(new[] { "--setup-and-run" }, HostingMode.SetupAndRun)]
    [TestCase(new[] { "--Unsubscribe" }, HostingMode.Unsubscribe)]
    public void Parses_the_mode(string[] args, HostingMode expected) =>
        Assert.That(HostingModeParser.Parse(args).Mode, Is.EqualTo(expected));

    [Test]
    public void Passes_other_arguments_through() =>
        Assert.That(HostingModeParser.Parse(["--setup", "--urls", "http://+:8080"]).RemainingArgs, Is.EqualTo(["--urls", "http://+:8080"]));

    [TestCase("--setup", "--setup-and-run")]
    [TestCase("--setup", "--unsubscribe")]
    public void Refuses_two_modes(string first, string second) =>
        Assert.Throws<ArgumentException>(() => HostingModeParser.Parse([first, second]));
}
