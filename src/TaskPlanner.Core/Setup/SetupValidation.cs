using System;

namespace TaskPlanner.Core.Setup
{
    public sealed class ValidationResult
    {
        private ValidationResult(bool isValid, string? normalized, string? error)
        {
            IsValid = isValid;
            Normalized = normalized;
            Error = error;
        }

        public bool IsValid { get; }
        public string? Normalized { get; }
        public string? Error { get; }

        public static ValidationResult Ok(string normalized) => new ValidationResult(true, normalized, null);

        public static ValidationResult Fail(string error) => new ValidationResult(false, null, error);
    }

    /// <summary>First-run screen: tenant ID and client ID are typed in, never compiled in (SPEC section 6).</summary>
    public static class SetupValidation
    {
        public static ValidationResult ValidateTenantId(string? input)
        {
            var value = (input ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return ValidationResult.Fail("Enter the Directory (tenant) ID from the app registration's Overview page.");
            }

            var lower = value.ToLowerInvariant();
            if (lower == "common" || lower == "organizations" || lower == "consumers")
            {
                return ValidationResult.Fail("Task Planner is single-tenant: enter your organization's Directory (tenant) ID, a GUID, not \"" + value + "\".");
            }

            return Guid("Directory (tenant) ID", value);
        }

        public static ValidationResult ValidateClientId(string? input)
        {
            var value = (input ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return ValidationResult.Fail("Enter the Application (client) ID from the app registration's Overview page.");
            }

            return Guid("Application (client) ID", value);
        }

        private static ValidationResult Guid(string label, string value)
        {
            if (!System.Guid.TryParse(value, out var g))
            {
                return ValidationResult.Fail(label + " must be a GUID like 00000000-0000-0000-0000-000000000000.");
            }

            if (g == System.Guid.Empty)
            {
                return ValidationResult.Fail(label + " cannot be all zeros.");
            }

            return ValidationResult.Ok(g.ToString("D"));
        }
    }
}
