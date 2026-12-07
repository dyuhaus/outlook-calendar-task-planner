using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TaskPlanner.Core.Logging
{
    /// <summary>
    /// Last line of defence for logs and exports (SPEC section 12): removes tokens, e-mail addresses and any
    /// registered sensitive value (task titles, account names) from text before it is written.
    /// </summary>
    public static class LogRedactor
    {
        public const string Mask = "[redacted]";

        private const RegexOptions Options = RegexOptions.CultureInvariant;

        private static readonly Regex Bearer = new Regex(@"\b(?:[Bb]earer|BEARER|PoP|pop)\s+[A-Za-z0-9\-\._~\+/]+=*", Options);
        private static readonly Regex Jwt = new Regex(@"eyJ[A-Za-z0-9_\-]{4,}\.[A-Za-z0-9_\-]{4,}(?:\.[A-Za-z0-9_\-]*)*", Options);
        private static readonly Regex SecretParameter = new Regex(
            @"(?<=[?&#]|^)(access_token|refresh_token|id_token|code|client_secret|client_assertion|assertion|password|session_state)=([^&\s""'#]+)",
            Options | RegexOptions.IgnoreCase);
        private static readonly Regex RefreshToken = new Regex(@"\b[01]\.A[A-Za-z0-9_\-\.\*]{30,}", Options);
        private static readonly Regex Email = new Regex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}", Options);
        private static readonly Regex LongBlob = new Regex(@"[A-Za-z0-9+/_=\-\.]{400,}", Options);

        public static string Redact(string? text, IEnumerable<string>? sensitiveValues = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var result = text!;
            if (sensitiveValues != null)
            {
                foreach (var value in sensitiveValues.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct().OrderByDescending(v => v.Length))
                {
                    if (value.Length < 2)
                    {
                        continue;
                    }

                    var pattern = Regex.Escape(value);
                    if (value.Length < 6)
                    {
                        pattern = "(?<![A-Za-z0-9])" + pattern + "(?![A-Za-z0-9])";
                    }

                    result = Regex.Replace(result, pattern, Mask, Options | RegexOptions.IgnoreCase);
                }
            }

            result = Bearer.Replace(result, m => m.Value.Substring(0, m.Value.IndexOfAny(new[] { ' ', '\t' })) + " " + Mask);
            result = Jwt.Replace(result, Mask);
            result = SecretParameter.Replace(result, m => m.Groups[1].Value + "=" + Mask);
            result = RefreshToken.Replace(result, Mask);
            result = Email.Replace(result, Mask);
            result = LongBlob.Replace(result, Mask);
            return result;
        }
    }
}

namespace TaskPlanner.Core.Logging
{
    /// <summary>Which MSAL log lines are worth keeping (Gate 1 finding: routine metrics were logged as warnings).</summary>
    public static class MsalLogFilter
    {
        private static readonly string[] Routine =
        {
            "[LogMetricsFromAuthResult]", "TokenEndpoint:", "already finalized telemetry",
            "MsaDeviceOperationProvider is not available", // consumer-account device registration; never applies to a work account (Gate 2)
        };

        public static bool ShouldLog(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return false;
            }

            foreach (var marker in Routine)
            {
                if (message!.IndexOf(marker, System.StringComparison.Ordinal) >= 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>The expected miss before WAM signs in with the Windows account: logged as information, not an error.</summary>
        public static bool IsExpectedMiss(string? message) =>
            message != null && message.IndexOf("Could not find an account. Local account ID is not present", System.StringComparison.Ordinal) >= 0;
    }
}
