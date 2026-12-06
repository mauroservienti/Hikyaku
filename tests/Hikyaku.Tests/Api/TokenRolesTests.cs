using System.Security.Claims;
using Hikyaku.Api;
using NUnit.Framework;

namespace Hikyaku.Tests.Api;

public class TokenRolesTests
{
    [Test]
    public void Reads_a_flat_claim_with_several_values() =>
        Assert.That(TokenRoles.Read(Principal(("roles", "reader"), ("roles", "writer")), "roles"), Is.EquivalentTo(new[] { "reader", "writer" }));

    [Test]
    public void Reads_a_single_string() =>
        Assert.That(TokenRoles.Read(Principal(("roles", "admin")), "roles"), Is.EqualTo(new[] { "admin" }));

    [Test]
    public void Reads_a_claim_whose_name_has_a_colon() =>
        Assert.That(TokenRoles.Read(Principal(("cognito:groups", "writer")), "cognito:groups"), Is.EqualTo(new[] { "writer" }));

    [Test]
    public void Reads_a_claim_whose_name_has_dots() =>
        Assert.That(TokenRoles.Read(Principal(("https://example.com/roles", "reader")), "https://example.com/roles"), Is.EqualTo(new[] { "reader" }));

    [Test]
    public void Follows_a_dotted_path_into_a_JSON_object() =>
        Assert.That(TokenRoles.Read(Principal(("realm_access", """{"roles":["offline_access","writer"]}""")), "realm_access.roles"), Is.EqualTo(new[] { "writer" }));

    [Test]
    public void Follows_a_dotted_path_to_a_string() =>
        Assert.That(TokenRoles.Read(Principal(("resource_access", """{"hikyaku":{"role":"admin"}}""")), "resource_access.hikyaku.role"), Is.EqualTo(new[] { "admin" }));

    [Test]
    public void Reads_a_JSON_array_value() =>
        Assert.That(TokenRoles.Read(Principal(("roles", """["reader","admin"]""")), "roles"), Is.EquivalentTo(new[] { "reader", "admin" }));

    [Test]
    public void Matches_role_names_case_insensitively() =>
        Assert.That(TokenRoles.Read(Principal(("roles", "Admin"), ("roles", "WRITER")), "roles"), Is.EquivalentTo(new[] { "admin", "writer" }));

    [Test]
    public void Ignores_other_role_names() =>
        Assert.That(TokenRoles.Read(Principal(("roles", "superuser"), ("roles", "readers")), "roles"), Is.Empty);

    [TestCase("roles")]
    [TestCase("realm_access.roles")]
    [TestCase("realm_access.missing.roles")]
    public void Finds_nothing_when_the_claim_is_missing(string rolesClaim) =>
        Assert.That(TokenRoles.Read(Principal(("realm_access", "not json")), rolesClaim), Is.Empty);

    static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(claim => new Claim(claim.Type, claim.Value)), "test"));
}
