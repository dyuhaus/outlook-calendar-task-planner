using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Identity;

/// <summary>SPEC section 6 "Account binding" and control C8 (wrong account, no writes).</summary>
[TestClass]
public class BindingCheckTests
{
    private static AccountBinding Stored() => new() { TenantId = Fake.TenantId, UserObjectId = Fake.UserObjectId, CalendarId = Fake.CalendarId, BoundAtUtc = Utc.At(2026, 11, 18) };

    [TestMethod]
    public void First_sign_in_is_not_bound_and_allows_no_writes()
    {
        var r = BindingCheck.Evaluate(null, new ObservedAccount(Fake.TenantId, Fake.UserObjectId, Fake.CalendarId), Fake.TenantId);
        Assert.AreEqual(BindingStatus.NotBound, r.Status);
        Assert.IsFalse(r.WritesAllowed);
    }

    [TestMethod]
    public void Same_tenant_user_and_calendar_match_ignoring_guid_case()
    {
        var r = BindingCheck.Evaluate(Stored(), new ObservedAccount(Fake.TenantId.ToUpperInvariant(), Fake.UserObjectId.ToUpperInvariant(), Fake.CalendarId), Fake.TenantId);
        Assert.AreEqual(BindingStatus.Match, r.Status);
        Assert.IsTrue(r.WritesAllowed);
        Assert.AreEqual(0, r.Mismatched.Count);
    }

    [TestMethod]
    public void A_different_user_is_a_mismatch_with_no_writes()
    {
        var r = BindingCheck.Evaluate(Stored(), new ObservedAccount(Fake.TenantId, "99999999-9999-9999-9999-999999999999", Fake.CalendarId), Fake.TenantId);
        Assert.AreEqual(BindingStatus.Mismatch, r.Status);
        Assert.IsFalse(r.WritesAllowed);
        CollectionAssert.AreEqual(new[] { "user" }, r.Mismatched.ToArray());
    }

    [TestMethod]
    public void A_different_calendar_is_a_mismatch_and_calendar_ids_are_case_sensitive()
    {
        var r = BindingCheck.Evaluate(Stored(), new ObservedAccount(Fake.TenantId, Fake.UserObjectId, Fake.CalendarId.ToLowerInvariant()), Fake.TenantId);
        Assert.AreEqual(BindingStatus.Mismatch, r.Status);
        CollectionAssert.AreEqual(new[] { "calendar" }, r.Mismatched.ToArray());
    }

    [TestMethod]
    public void A_different_tenant_is_a_mismatch_even_before_binding()
    {
        const string other = "22222222-2222-2222-2222-222222222222";
        var unbound = BindingCheck.Evaluate(null, new ObservedAccount(other, Fake.UserObjectId, Fake.CalendarId), Fake.TenantId);
        Assert.AreEqual(BindingStatus.Mismatch, unbound.Status);
        CollectionAssert.Contains(unbound.Mismatched.ToArray(), "tenant");

        var bound = BindingCheck.Evaluate(Stored(), new ObservedAccount(other, Fake.UserObjectId, Fake.CalendarId), other);
        Assert.AreEqual(BindingStatus.Mismatch, bound.Status);
        CollectionAssert.Contains(bound.Mismatched.ToArray(), "tenant");
    }

    [TestMethod]
    public void Missing_observed_values_fail_closed()
    {
        var r = BindingCheck.Evaluate(Stored(), new ObservedAccount(Fake.TenantId, null, null), Fake.TenantId);
        Assert.AreEqual(BindingStatus.Mismatch, r.Status);
        CollectionAssert.AreEquivalent(new[] { "user", "calendar" }, r.Mismatched.ToArray());

        var unbound = BindingCheck.Evaluate(null, new ObservedAccount(Fake.TenantId, "", Fake.CalendarId), Fake.TenantId);
        Assert.AreEqual(BindingStatus.Mismatch, unbound.Status);
    }

    [TestMethod]
    public void Create_records_normalised_ids_and_time()
    {
        var b = BindingCheck.Create(new ObservedAccount(Fake.TenantId.ToUpperInvariant(), Fake.UserObjectId.ToUpperInvariant(), Fake.CalendarId), Utc.At(2026, 11, 18, 15));
        Assert.AreEqual(Fake.TenantId, b.TenantId);
        Assert.AreEqual(Fake.UserObjectId, b.UserObjectId);
        Assert.AreEqual(Fake.CalendarId, b.CalendarId);
        Assert.AreEqual(Utc.At(2026, 11, 18, 15), b.BoundAtUtc);
        Assert.ThrowsExactly<ArgumentException>(() => BindingCheck.Create(new ObservedAccount(Fake.TenantId, "", Fake.CalendarId), Utc.At(2026, 11, 18)));
    }

    [TestMethod]
    public void Rebind_is_offered_only_for_a_mismatch_inside_the_configured_tenant()
    {
        const string otherUser = "99999999-9999-9999-9999-999999999999";
        const string otherTenant = "22222222-2222-2222-2222-222222222222";

        var differentUser = new ObservedAccount(Fake.TenantId, otherUser, Fake.CalendarId);
        Assert.IsTrue(BindingCheck.CanRebind(BindingCheck.Evaluate(Stored(), differentUser, Fake.TenantId), differentUser, Fake.TenantId));

        // The owner changed the tenant ID in setup on purpose: the new tenant may be bound.
        var newTenant = new ObservedAccount(otherTenant, otherUser, "AAMkNewCalendar=");
        Assert.IsTrue(BindingCheck.CanRebind(BindingCheck.Evaluate(Stored(), newTenant, otherTenant), newTenant, otherTenant));

        // Signed in to a tenant other than the one entered at setup: never.
        Assert.IsFalse(BindingCheck.CanRebind(BindingCheck.Evaluate(Stored(), newTenant, Fake.TenantId), newTenant, Fake.TenantId));

        // Nothing to re-bind when it matches or is not bound yet, or when the observed account is incomplete.
        var same = new ObservedAccount(Fake.TenantId, Fake.UserObjectId, Fake.CalendarId);
        Assert.IsFalse(BindingCheck.CanRebind(BindingCheck.Evaluate(Stored(), same, Fake.TenantId), same, Fake.TenantId));
        Assert.IsFalse(BindingCheck.CanRebind(BindingCheck.Evaluate(null, same, Fake.TenantId), same, Fake.TenantId));
        var incomplete = new ObservedAccount(Fake.TenantId, null, Fake.CalendarId);
        Assert.IsFalse(BindingCheck.CanRebind(BindingCheck.Evaluate(Stored(), incomplete, Fake.TenantId), incomplete, Fake.TenantId));
    }
}
