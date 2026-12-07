using System;
using System.Collections.Generic;

namespace TaskPlanner.Core.Identity
{
    /// <summary>Control C8: the tenant, user and primary calendar must match the binding recorded at first sign-in.</summary>
    public static class BindingCheck
    {
        public static BindingCheckResult Evaluate(AccountBinding? stored, ObservedAccount observed, string configuredTenantId)
        {
            if (observed == null)
            {
                throw new ArgumentNullException(nameof(observed));
            }

            var mismatched = new List<string>();
            if (!SameGuid(observed.TenantId, configuredTenantId) || (stored != null && !SameGuid(observed.TenantId, stored.TenantId)))
            {
                mismatched.Add("tenant");
            }

            if (stored == null)
            {
                if (string.IsNullOrWhiteSpace(observed.UserObjectId))
                {
                    mismatched.Add("user");
                }

                if (string.IsNullOrWhiteSpace(observed.CalendarId))
                {
                    mismatched.Add("calendar");
                }

                return mismatched.Count == 0
                    ? new BindingCheckResult(BindingStatus.NotBound, mismatched)
                    : new BindingCheckResult(BindingStatus.Mismatch, mismatched);
            }

            if (!SameGuid(observed.UserObjectId, stored.UserObjectId))
            {
                mismatched.Add("user");
            }

            if (string.IsNullOrEmpty(observed.CalendarId) || !string.Equals(observed.CalendarId, stored.CalendarId, StringComparison.Ordinal))
            {
                mismatched.Add("calendar");
            }

            return new BindingCheckResult(mismatched.Count == 0 ? BindingStatus.Match : BindingStatus.Mismatch, mismatched);
        }

        /// <summary>
        /// Whether the user may re-bind to the account now signed in: only after a mismatch, only when the signed-in tenant is
        /// the one entered at setup, and only when tenant, user and calendar are all known.
        /// </summary>
        public static bool CanRebind(BindingCheckResult result, ObservedAccount observed, string configuredTenantId)
        {
            if (result == null || observed == null || result.Status != BindingStatus.Mismatch)
            {
                return false;
            }

            return SameGuid(observed.TenantId, configuredTenantId)
                && Guid.TryParse(observed.UserObjectId, out var user) && user != Guid.Empty
                && !string.IsNullOrWhiteSpace(observed.CalendarId);
        }

        public static AccountBinding Create(ObservedAccount observed, DateTime nowUtc)
        {
            if (observed == null)
            {
                throw new ArgumentNullException(nameof(observed));
            }

            if (!Guid.TryParse(observed.TenantId, out var tenant) || tenant == Guid.Empty
                || !Guid.TryParse(observed.UserObjectId, out var user) || user == Guid.Empty
                || string.IsNullOrWhiteSpace(observed.CalendarId))
            {
                throw new ArgumentException("A binding needs a tenant ID, a user object ID and a calendar ID.", nameof(observed));
            }

            return new AccountBinding
            {
                TenantId = tenant.ToString("D"),
                UserObjectId = user.ToString("D"),
                CalendarId = observed.CalendarId,
                BoundAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
            };
        }

        private static bool SameGuid(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return false;
            }

            if (Guid.TryParse(a, out var ga) && Guid.TryParse(b, out var gb))
            {
                return ga == gb && ga != Guid.Empty;
            }

            return string.Equals(a!.Trim(), b!.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
