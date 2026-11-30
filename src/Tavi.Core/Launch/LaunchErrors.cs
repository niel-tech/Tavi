namespace Tavi.Core.Launch;

/// <summary>
/// Maps Win32 error numbers returned by the process-creation and shell APIs to the typed outcomes the UI localizes.
/// Messages are neutral English fallbacks for logs and details; the UI presents text per <see cref="LaunchErrorCode"/>.
/// No message ever contains a command line, credential or user name.
/// </summary>
public static class LaunchErrors
{
    public static LaunchResult FromWin32(int error)
    {
        // Some APIs report a FACILITY_WIN32 HRESULT (0x8007xxxx) instead of the code; the low word is the Win32 code.
        if ((unchecked((uint)error) & 0xFFFF0000) == 0x80070000) error &= 0xFFFF;
        var (outcome, code, message) = error switch
        {
            2 or 3 or 15 or 21 or 53 or 67 or 123 or 267 or 1231 =>
                (LaunchOutcome.Failed, LaunchErrorCode.PathNotFound, "The file, folder or working directory was not found or is not reachable."),
            5 => (LaunchOutcome.Denied, LaunchErrorCode.AccessDenied, "Access was denied."),
            193 or 216 => (LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, "The file is not a valid program for this system."),
            87 or 206 => (LaunchOutcome.Failed, LaunchErrorCode.InvalidPlan, "Windows rejected the command line or one of its parameters."),
            225 or 1260 or 4551 =>
                (LaunchOutcome.Denied, LaunchErrorCode.PolicyDenied, "A security policy blocked this program."),
            740 => (LaunchOutcome.Denied, LaunchErrorCode.ElevationRequired, "The program requires elevation. Use Run as administrator."),
            1155 => (LaunchOutcome.Unsupported, LaunchErrorCode.InvalidPlan, "No application is associated with this item."),
            1219 => (LaunchOutcome.Denied, LaunchErrorCode.CredentialConflict, "Windows already has a connection to this server with other credentials."),
            1223 => (LaunchOutcome.Cancelled, LaunchErrorCode.Cancelled, "The request was cancelled."),
            1326 => (LaunchOutcome.Denied, LaunchErrorCode.InvalidCredentials, "The user name or password is incorrect."),
            1327 or 1328 or 1329 or 1330 or 1331 or 1385 or 1792 or 1793 or 1907 or 1909 =>
                (LaunchOutcome.Denied, LaunchErrorCode.PolicyDenied, "The account is restricted, disabled, locked or may not sign in this way."),
            1058 or 1060 or 1243 =>
                (LaunchOutcome.Unsupported, LaunchErrorCode.SecondaryLogonUnavailable, "The Secondary Logon service is unavailable."),
            _ => (LaunchOutcome.Failed, LaunchErrorCode.Unknown, $"Windows reported error {error}."),
        };

        return new LaunchResult(outcome, code, NativeError: error, Message: message);
    }
}
