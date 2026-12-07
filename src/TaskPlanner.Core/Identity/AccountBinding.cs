using System;
using System.Collections.Generic;

namespace TaskPlanner.Core.Identity
{
    /// <summary>The account the app was set up with (SPEC section 6, "Account binding").</summary>
    public sealed class AccountBinding
    {
        public string TenantId { get; set; } = "";
        public string UserObjectId { get; set; } = "";
        public string CalendarId { get; set; } = "";
        public DateTime BoundAtUtc { get; set; }
    }

    /// <summary>What the current sign-in and calendar read returned.</summary>
    public sealed class ObservedAccount
    {
        public ObservedAccount(string? tenantId, string? userObjectId, string? calendarId)
        {
            TenantId = tenantId ?? "";
            UserObjectId = userObjectId ?? "";
            CalendarId = calendarId ?? "";
        }

        public string TenantId { get; }
        public string UserObjectId { get; }
        public string CalendarId { get; }
    }

    public enum BindingStatus
    {
        NotBound,
        Match,
        Mismatch,
    }

    public sealed class BindingCheckResult
    {
        public BindingCheckResult(BindingStatus status, IReadOnlyList<string> mismatched)
        {
            Status = status;
            Mismatched = mismatched;
        }

        public BindingStatus Status { get; }

        /// <summary>Which of "tenant", "user", "calendar" differ.</summary>
        public IReadOnlyList<string> Mismatched { get; }

        /// <summary>Control C8: calendar writes are allowed only when the binding matches.</summary>
        public bool WritesAllowed => Status == BindingStatus.Match;
    }
}
