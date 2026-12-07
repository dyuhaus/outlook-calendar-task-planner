using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using MsalLogLevel = Microsoft.Identity.Client.LogLevel;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.App.Auth
{
    internal enum SignInStatus
    {
        SignedIn,
        NeedsInteraction,
        Canceled,
        Failed,
    }

    internal sealed class SignInOutcome
    {
        public SignInStatus Status { get; set; }

        /// <summary>MSAL error code, e.g. "wam_runtime_init_failed" or "invalid_grant".</summary>
        public string? ErrorCode { get; set; }

        /// <summary>Entra error, e.g. "AADSTS65001".</summary>
        public string? AadstsCode { get; set; }

        public string? CorrelationId { get; set; }

        /// <summary>True when Windows sign-in (WAM) failed in a way the Edge fallback may get around.</summary>
        public bool OfferBrowser { get; set; }
    }

    /// <summary>
    /// Sign-in through MSAL (SPEC section 6). Primary: Windows Web Account Manager (WAM), single sign-on with the
    /// Windows work account. Fallback, only when the user chooses it after WAM fails: Edge, authorization code with PKCE,
    /// redirect to http://localhost. One delegated scope: Calendars.ReadWrite.
    /// Tokens: access tokens stay in MSAL's in-memory cache; refresh tokens stay in WAM. No token cache is written to
    /// disk, so after a restart in browser mode the user signs in again.
    /// </summary>
    internal sealed class SignInService
    {
        private static readonly string[] Scopes = { "https://graph.microsoft.com/Calendars.ReadWrite" };
        private static readonly Regex Aadsts = new Regex(@"AADSTS\d{4,6}", RegexOptions.CultureInvariant);

        private readonly ILog _log;
        private readonly Func<IntPtr> _parentWindow;
        private readonly IPublicClientApplication _wam;
        private readonly Lazy<IPublicClientApplication> _browser;
        private IAccount? _account;

        public SignInService(string tenantId, string clientId, string? boundUserObjectId, ILog log, Func<IntPtr> parentWindow)
        {
            _log = log;
            _parentWindow = parentWindow;
            BoundUserObjectId = boundUserObjectId;
            var tenant = Guid.Parse(tenantId);

            var wamBuilder = PublicClientApplicationBuilder.Create(clientId)
                .WithAuthority(AzureCloudInstance.AzurePublic, tenant)
                .WithClientName("TaskPlanner")
                .WithClientVersion(AppInfo.Version)
                .WithLogging(MsalLog, MsalLogLevel.Warning, false, false)
                .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { Title = AppInfo.ProductName });
            try
            {
                WamAvailable = wamBuilder.IsBrokerAvailable();
            }
            catch (Exception ex)
            {
                WamAvailable = false;
                _log.Exception(Infrastructure.Logging.LogLevel.Warn, "Auth", "signin.wam-check-failed", ex);
            }

            _wam = wamBuilder.Build();
            _browser = new Lazy<IPublicClientApplication>(() => PublicClientApplicationBuilder.Create(clientId)
                .WithAuthority(AzureCloudInstance.AzurePublic, tenant)
                .WithRedirectUri("http://localhost")
                .WithClientName("TaskPlanner")
                .WithClientVersion(AppInfo.Version)
                .WithLogging(MsalLog, MsalLogLevel.Warning, false, false)
                .Build());
        }

        public bool WamAvailable { get; }

        public bool UsingBrowser { get; private set; }

        public string MethodText => UsingBrowser ? "Edge browser (fallback)" : "Windows sign-in (WAM)";

        public string? BoundUserObjectId { get; set; }

        /// <summary>Shown on screen to confirm the account. Never logged (it is registered as a sensitive value).</summary>
        public string? Username { get; private set; }

        public string? TenantId { get; private set; }

        public string? UserObjectId { get; private set; }

        public bool IsSignedIn => UserObjectId != null;

        public void UseBrowser()
        {
            UsingBrowser = true;
            _account = null;
            _log.Info("Auth", "signin.method", LogField.Of("method", "browser"));
        }

        /// <summary>Silent first. Interactive only when <paramref name="allowInteractive"/> (a user action).</summary>
        public async Task<SignInOutcome> SignInAsync(bool allowInteractive, CancellationToken cancellationToken)
        {
            try
            {
                var result = await SilentAsync(cancellationToken);
                Accept(result, "silent");
                return new SignInOutcome { Status = SignInStatus.SignedIn };
            }
            catch (MsalUiRequiredException ex)
            {
                _log.Info("Auth", "signin.interaction-needed", LogField.Of("error", ex.ErrorCode), LogField.Of("method", Method));
                if (!allowInteractive)
                {
                    return new SignInOutcome { Status = SignInStatus.NeedsInteraction, ErrorCode = ex.ErrorCode };
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                var failed = Failure(ex, "silent");
                if (!allowInteractive || !failed.OfferBrowser)
                {
                    return failed;
                }
            }

            try
            {
                var result = await InteractiveAsync(cancellationToken);
                Accept(result, "interactive");
                return new SignInOutcome { Status = SignInStatus.SignedIn };
            }
            catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError)
            {
                _log.Info("Auth", "signin.canceled", LogField.Of("method", Method));
                return new SignInOutcome { Status = SignInStatus.Canceled };
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                return Failure(ex, "interactive");
            }
        }

        /// <summary>Token provider for the Graph client: silent only, from memory or WAM.</summary>
        public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
        {
            try
            {
                var result = await SilentAsync(cancellationToken);
                return result.AccessToken;
            }
            catch (MsalUiRequiredException ex)
            {
                throw new AuthenticationRequiredException("Interaction required (" + ex.ErrorCode + ").");
            }
        }

        public async Task SignOutAsync()
        {
            var app = UsingBrowser ? _browser.Value : _wam;
            foreach (var account in await app.GetAccountsAsync())
            {
                await app.RemoveAsync(account);
            }

            _account = null;
            Username = null;
            UserObjectId = null;
            TenantId = null;
            _log.Info("Auth", "signin.signed-out", LogField.Of("method", Method));
        }

        private string Method => UsingBrowser ? "browser" : "wam";

        private async Task<AuthenticationResult> SilentAsync(CancellationToken cancellationToken)
        {
            if (UsingBrowser)
            {
                var account = _account ?? (await _browser.Value.GetAccountsAsync()).FirstOrDefault();
                if (account == null)
                {
                    throw new MsalUiRequiredException("no_account", "Sign in with the browser.");
                }

                return await _browser.Value.AcquireTokenSilent(Scopes, account).ExecuteAsync(cancellationToken);
            }

            var wamAccount = _account;
            if (wamAccount == null && !string.IsNullOrEmpty(BoundUserObjectId))
            {
                wamAccount = (await _wam.GetAccountsAsync()).FirstOrDefault(a => string.Equals(a.HomeAccountId?.ObjectId, BoundUserObjectId, StringComparison.OrdinalIgnoreCase));
            }

            return await _wam.AcquireTokenSilent(Scopes, wamAccount ?? PublicClientApplication.OperatingSystemAccount).ExecuteAsync(cancellationToken);
        }

        private async Task<AuthenticationResult> InteractiveAsync(CancellationToken cancellationToken)
        {
            var parent = _parentWindow();
            if (UsingBrowser)
            {
                return await _browser.Value.AcquireTokenInteractive(Scopes)
                    .WithParentActivityOrWindow(parent)
                    .WithUseEmbeddedWebView(false)
                    .WithPrompt(Prompt.SelectAccount)
                    .WithSystemWebViewOptions(new SystemWebViewOptions
                    {
                        OpenBrowserAsync = SystemWebViewOptions.OpenWithEdgeBrowserAsync,
                        HtmlMessageSuccess = "Signed in to Task Planner. You can close this tab.",
                        HtmlMessageError = "Task Planner sign-in did not finish. You can close this tab and try again.",
                    })
                    .ExecuteAsync(cancellationToken);
            }

            return await _wam.AcquireTokenInteractive(Scopes)
                .WithParentActivityOrWindow(parent)
                .WithAccount(_account ?? PublicClientApplication.OperatingSystemAccount)
                .ExecuteAsync(cancellationToken);
        }

        private void Accept(AuthenticationResult result, string how)
        {
            _account = result.Account;
            Username = result.Account?.Username;
            TenantId = result.TenantId;
            UserObjectId = !string.IsNullOrEmpty(result.UniqueId) ? result.UniqueId : result.Account?.HomeAccountId?.ObjectId;
            _log.Info("Auth", "signin.ok",
                LogField.Of("method", Method),
                LogField.Of("how", how),
                LogField.Of("source", result.AuthenticationResultMetadata?.TokenSource.ToString()),
                LogField.Of("expiresInMin", (int)(result.ExpiresOn - DateTimeOffset.UtcNow).TotalMinutes),
                LogField.Of("correlationId", result.CorrelationId));
        }

        private SignInOutcome Failure(Exception ex, string how)
        {
            var outcome = new SignInOutcome { Status = SignInStatus.Failed, OfferBrowser = !UsingBrowser };
            if (ex is MsalServiceException service)
            {
                outcome.ErrorCode = service.ErrorCode;
                outcome.AadstsCode = Aadsts.Match(service.Message ?? string.Empty).Value;
                outcome.CorrelationId = service.CorrelationId;
                outcome.OfferBrowser = false; // an Entra policy answer: the browser would get the same answer
            }
            else if (ex is MsalException msal)
            {
                outcome.ErrorCode = msal.ErrorCode;
            }
            else
            {
                outcome.ErrorCode = ex.GetType().Name;
            }

            _log.Warn("Auth", "signin.failed",
                LogField.Of("method", Method),
                LogField.Of("how", how),
                LogField.Of("error", outcome.ErrorCode),
                LogField.Of("aadsts", string.IsNullOrEmpty(outcome.AadstsCode) ? null : outcome.AadstsCode),
                LogField.Of("correlationId", outcome.CorrelationId),
                LogField.Of("type", ex.GetType().Name));
            return outcome;
        }

        private void MsalLog(MsalLogLevel level, string message, bool containsPii)
        {
            if (containsPii || !Core.Logging.MsalLogFilter.ShouldLog(message))
            {
                return; // routine MSAL metrics are not logged (Gate 1 finding)
            }

            var mapped = Core.Logging.MsalLogFilter.IsExpectedMiss(message) ? Infrastructure.Logging.LogLevel.Info
                : level == MsalLogLevel.Error ? Infrastructure.Logging.LogLevel.Error : Infrastructure.Logging.LogLevel.Warn;
            _log.Write(mapped, "MSAL", "msal.log", LogField.Of("message", message));
        }
    }
}
