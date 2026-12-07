using TaskPlanner.Core.Logging;

namespace TaskPlanner.Core.Tests.Logging;

/// <summary>Gate 1 finding: MSAL logged its routine metrics as warnings, about 9 lines per sync.</summary>
[TestClass]
public class MsalLogFilterTests
{
    [TestMethod]
    [DataRow("False MSAL 4.92.0.0 MSAL.Desktop 4.8 or later Windows 10 Enterprise [2026-11-18 18:24:38Z - x] (TaskPlanner: 0.1.0)   [LogMetricsFromAuthResult] Cache Refresh Reason: NotApplicable")]
    [DataRow("False MSAL 4.92.0.0 MSAL.Desktop 4.8 or later Windows 10 Enterprise [2026-11-18 18:24:38Z - x] (TaskPlanner: 0.1.0) TokenEndpoint: ****")]
    [DataRow("False MSAL 4.92.0.0 MSAL.Desktop [2026-11-18 18:21:57Z] (TaskPlanner: 0.1.0) [MSAL:0002:9e7aaa79] WARNING ValidateParams:378 Attempted to add a field to already finalized telemetry. Ignoring this field.")]
    [DataRow("False MSAL 4.92.0.0 MSAL.Desktop 4.8 or later Windows 10 Enterprise [2026-11-19 13:10:22Z] (TaskPlanner: 0.2.0) [MSAL:0129:55d46872] WARNING TryEnqueueMsaDeviceCredentialAcquisitionAndContinue:1351 MsaDeviceOperationProvider is not available. Not attempting to register the device.")]
    public void Routine_metrics_and_telemetry_lines_are_dropped(string message) => Assert.IsFalse(MsalLogFilter.ShouldLog(message));

    [TestMethod]
    [DataRow("False MSAL 4.92.0.0 [RuntimeBroker] WAM_provider_error_3399614473 WAM Error    Error Code: 3399614473   Error Message: ApiContractViolation")]
    [DataRow("False MSAL 4.92.0.0 Exception type: Microsoft.Identity.Client.MsalUiRequiredException")]
    public void Real_problems_are_kept(string message) => Assert.IsTrue(MsalLogFilter.ShouldLog(message));

    [TestMethod]
    public void The_first_silent_miss_before_windows_sign_in_is_information_not_an_error()
    {
        // Gate 2 log review: one MSAL "error" at each start, before the silent sign-in with the Windows account succeeds.
        Assert.IsTrue(MsalLogFilter.IsExpectedMiss("False MSAL 4.92.0.0 [MSAL:0001:abc] ERROR   ErrorInternalImpl:134 Created an error: 8xg43, StatusInternal::InteractionRequired, InternalEvent::None, Error Code 0, Context 'Could not find an account. Local account ID is not present'"));
        Assert.IsFalse(MsalLogFilter.IsExpectedMiss("False MSAL 4.92.0.0 [RuntimeBroker] WAM_provider_error_3399614473 WAM Error"));
        Assert.IsFalse(MsalLogFilter.IsExpectedMiss(null));
    }

    [TestMethod]
    public void Empty_messages_are_dropped() => Assert.IsFalse(MsalLogFilter.ShouldLog(null));
}
