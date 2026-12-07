using TaskPlanner.Core.Identity;

namespace TaskPlanner.Core.Tests.Identity;

/// <summary>Plain-words sign-in errors (Gate 1 finding: a missing admin consent showed only a raw WAM code).</summary>
[TestClass]
public class SignInErrorTextTests
{
    [TestMethod]
    [DataRow("WAM_provider_error_3399614473", null, "admin consent")]
    [DataRow("unknown_broker_error", null, "admin consent")]
    [DataRow("invalid_grant", "AADSTS65001", "admin consent")]
    [DataRow("invalid_grant", "AADSTS90094", "admin consent")]
    [DataRow("invalid_grant", "AADSTS50105", "assigned")]
    [DataRow("invalid_grant", "AADSTS53003", "Conditional Access")]
    [DataRow("invalid_grant", "AADSTS53000", "Conditional Access")]
    [DataRow("invalid_client", "AADSTS700016", "tenant ID or client ID")]
    [DataRow("invalid_client", "AADSTS7000112", "disabled")]
    [DataRow("invalid_request", "AADSTS50011", "redirect URI")]
    [DataRow("invalid_client", "AADSTS7000218", "Mobile and desktop")]
    public void Known_codes_get_a_plain_explanation(string error, string? aadsts, string expectedPhrase)
    {
        var text = SignInErrorText.Describe(error, aadsts);
        Assert.IsTrue(text.Contains(expectedPhrase, StringComparison.OrdinalIgnoreCase), text);
    }

    [TestMethod]
    public void The_codes_are_always_kept_for_support()
    {
        var text = SignInErrorText.Describe("invalid_grant", "AADSTS65001");
        StringAssert.Contains(text, "invalid_grant");
        StringAssert.Contains(text, "AADSTS65001");
    }

    [TestMethod]
    public void Unknown_codes_still_say_what_failed()
    {
        var text = SignInErrorText.Describe("something_new", null);
        StringAssert.Contains(text, "something_new");
        Assert.IsTrue(text.StartsWith("Sign-in did not work", StringComparison.Ordinal), text);
    }
}
