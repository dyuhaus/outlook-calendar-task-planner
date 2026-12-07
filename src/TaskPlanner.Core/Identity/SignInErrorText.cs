using System;

namespace TaskPlanner.Core.Identity
{
    /// <summary>Sign-in errors in plain words, with the codes kept for support (Gate 1 finding).</summary>
    public static class SignInErrorText
    {
        public static string Describe(string? errorCode, string? aadstsCode)
        {
            var code = (errorCode ?? string.Empty).Trim();
            var aadsts = (aadstsCode ?? string.Empty).Trim().ToUpperInvariant();
            var codes = code + (aadsts.Length > 0 ? (code.Length > 0 ? ", " : string.Empty) + aadsts : string.Empty);
            string? plain = null;
            switch (aadsts)
            {
                case "AADSTS65001":
                case "AADSTS90094":
                case "AADSTS90095":
                    plain = AdminConsent;
                    break;
                case "AADSTS50105":
                    plain = "Your account is not assigned to Task Planner. In Entra, Enterprise applications, Task Planner, Users and groups: add your account.";
                    break;
                case "AADSTS53000":
                case "AADSTS53003":
                    plain = "Conditional Access blocked the sign-in. The Entra sign-in log shows which policy.";
                    break;
                case "AADSTS700016":
                    plain = "The tenant ID or client ID does not match an app registration in this organization. Check them in Settings, Change tenant or client ID.";
                    break;
                case "AADSTS7000112":
                    plain = "Task Planner is disabled for sign-in in Entra (Enterprise applications, Properties, Enabled for users to sign in).";
                    break;
                case "AADSTS50011":
                    plain = "The app registration is missing a redirect URI. It needs ms-appx-web://microsoft.aad.brokerplugin/<client ID> and http://localhost under Mobile and desktop applications.";
                    break;
                case "AADSTS7000218":
                    plain = "A redirect URI is on the Web platform. Move it to Mobile and desktop applications in the app registration.";
                    break;
            }

            if (plain == null && (string.Equals(code, "unknown_broker_error", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("WAM_provider_error", StringComparison.OrdinalIgnoreCase)))
            {
                plain = "Windows sign-in was refused. If Windows showed \"Need admin approval\", " + LowerFirst(AdminConsent);
            }

            if (plain == null)
            {
                return "Sign-in did not work" + (codes.Length > 0 ? " (" + codes + ")." : ".");
            }

            return plain + (codes.Length > 0 ? " (" + codes + ")" : string.Empty);
        }

        private const string AdminConsent = "An administrator must grant admin consent for Task Planner in Entra (App registrations, API permissions, Grant admin consent).";

        private static string LowerFirst(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s.Substring(1);
    }
}
