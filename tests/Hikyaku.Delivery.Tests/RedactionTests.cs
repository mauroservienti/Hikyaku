using NUnit.Framework;

namespace Hikyaku.Delivery.Tests;

public class RedactionTests
{
    [TestCase("POST https://hooks.zapier.com/hooks/catch/1/abc/ failed", "POST [redacted URL] failed")]
    [TestCase("Connection refused (http://10.0.0.5:8080/hook?token=x)", "Connection refused ([redacted URL])")]
    [TestCase("Timeout expired", "Timeout expired")]
    public void Removes_urls(string text, string expected) =>
        Assert.That(Redaction.Redact(text), Is.EqualTo(expected));

    [Test]
    public void Truncates_long_text() =>
        Assert.That(Redaction.Redact(new string('x', 5000)), Has.Length.EqualTo(Redaction.MaximumLength + 1));
}
