using TaskPlanner.Core.Setup;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Setup;

[TestClass]
public class SetupValidationTests
{
    [TestMethod]
    [DataRow("11111111-2222-3333-4444-555555555555")]
    [DataRow("  11111111-2222-3333-4444-555555555555 ")]
    [DataRow("{11111111-2222-3333-4444-555555555555}")]
    [DataRow("11111111-2222-3333-4444-555555555555 ")]
    public void Tenant_id_accepts_a_guid_and_normalises_it(string input)
    {
        var r = SetupValidation.ValidateTenantId(input);
        Assert.IsTrue(r.IsValid, r.Error);
        Assert.AreEqual(Fake.TenantId, r.Normalized);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("contoso.onmicrosoft.com")]
    [DataRow("common")]
    [DataRow("organizations")]
    [DataRow("consumers")]
    [DataRow("00000000-0000-0000-0000-000000000000")]
    [DataRow("11111111-2222-3333-4444-55555555555")]
    public void Tenant_id_rejects_anything_but_a_specific_tenant_guid(string? input)
    {
        var r = SetupValidation.ValidateTenantId(input);
        Assert.IsFalse(r.IsValid);
        Assert.IsFalse(string.IsNullOrWhiteSpace(r.Error));
        Assert.IsNull(r.Normalized);
    }

    [TestMethod]
    public void Common_endpoints_get_a_single_tenant_explanation()
        => Assert.IsTrue(SetupValidation.ValidateTenantId("common").Error!.Contains("single-tenant", StringComparison.OrdinalIgnoreCase));

    [TestMethod]
    public void Client_id_accepts_a_guid_and_rejects_others()
    {
        Assert.AreEqual(Fake.ClientId, SetupValidation.ValidateClientId(Fake.ClientId.ToUpperInvariant()).Normalized);
        Assert.IsFalse(SetupValidation.ValidateClientId("").IsValid);
        Assert.IsFalse(SetupValidation.ValidateClientId("not-a-guid").IsValid);
        Assert.IsFalse(SetupValidation.ValidateClientId(Guid.Empty.ToString()).IsValid);
    }
}
