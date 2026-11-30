using System.Text;
using Tavi.Core;
using Tavi.Core.Launch;
using Tavi.Windows.Native;

namespace Tavi.Windows.Launching;

/// <summary>
/// The only process Tavi starts under another account when that launch must also be an administrator.
/// It runs before the single-instance mutex, accepts an absolute executable plus its arguments, and requests
/// the ordinary UAC consent (<c>runas</c>) for that account. It never sees a password and never opens the dock.
/// </summary>
public static class ElevatedIdentityLaunch
{
    public const string Switch = "--tavi-elevated-launch";
    private const uint SeeMaskNoCloseProcess = 0x40, SeeMaskNoUi = 0x400;
    private const int ErrorInvalidParameter = 87;

    /// <summary><c>null</c> when this process is the dock. Any other result is the process exit code.</summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], Switch, StringComparison.Ordinal)) return null;
        if (args.Length < 3) return ErrorInvalidParameter;
        return Run(args[1], args[2], args.Length == 3 ? [] : args[3..]);
    }

    /// <summary>Command line of this same executable. The password is never one of the arguments.</summary>
    public static string CommandLine(string taviExecutable, string? workingDirectory, string target, IReadOnlyList<string> arguments) =>
        CommandLineEncoder.Encode(taviExecutable, [Switch, workingDirectory ?? "", target, .. arguments]);

    /// <summary>
    /// Command line of the trusted Windows PowerShell host. The other account can execute that host even when it
    /// cannot read Tavi. The script is one argument of plain text, not <c>-EncodedCommand</c>: CreateProcessWithLogonW
    /// accepts at most 1024 characters, and Base64 of UTF-16 needs about 2.7 characters per script character. The values
    /// stay PowerShell single-quoted literals, so they are data and never code. No execution policy is changed.
    /// </summary>
    public static string PowerShellCommandLine(string powershell, string? workingDirectory, string target, IReadOnlyList<string> arguments) =>
        CommandLineEncoder.Encode(powershell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", BuildScript(workingDirectory, target, arguments)]);

    /// <summary>The one-line script <see cref="PowerShellCommandLine"/> passes. Absolute paths only.</summary>
    public static string BuildScript(string? workingDirectory, string executable, IReadOnlyList<string> arguments)
    {
        if (!PathClassifier.IsAbsoluteFilePath(executable))
            throw new ArgumentException("The executable path is not absolute.", nameof(executable));
        if (!string.IsNullOrEmpty(workingDirectory) && !PathClassifier.IsAbsoluteFilePath(workingDirectory))
            throw new ArgumentException("The working directory is not absolute.", nameof(workingDirectory));

        // Start-Process wraps every Win32 failure in an InvalidOperationException without the code, so cancel, access
        // denied and path not found would all look alike. Process.Start keeps the Win32Exception as the inner exception.
        var script = new StringBuilder("$ErrorActionPreference='Stop';try{$i=New-Object System.Diagnostics.ProcessStartInfo;$i.FileName=")
            .Append(Literal(executable)).Append(';');
        if (arguments.Count > 0) script.Append("$i.Arguments=").Append(Literal(CommandLineEncoder.EncodeArguments(arguments))).Append(';');
        if (!string.IsNullOrEmpty(workingDirectory)) script.Append("$i.WorkingDirectory=").Append(Literal(workingDirectory)).Append(';');
        return script
            .Append("$i.UseShellExecute=$true;$i.Verb='runas';[void][System.Diagnostics.Process]::Start($i);exit 0}")
            .Append("catch{$e=$_.Exception;while($null -ne $e.InnerException){$e=$e.InnerException};")
            .Append("if($e -is [System.ComponentModel.Win32Exception]){exit $e.NativeErrorCode};exit $e.HResult}")
            .ToString();
    }

    /// <summary>A PowerShell single-quoted literal. Quotes inside the value are doubled; control characters are refused.</summary>
    private static string Literal(string value)
    {
        if (value.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new ArgumentException("The value contains a control character.", nameof(value));
        return "'" + value.Replace("'", "''") + "'";
    }

    /// <summary>Win32 exit code. Relative and device paths are refused before any shell call.</summary>
    public static int Run(string workingDirectory, string executable, IReadOnlyList<string> arguments)
    {
        if (!PathClassifier.IsAbsoluteFilePath(executable)) return ErrorInvalidParameter;
        if (workingDirectory.Length > 0 && !PathClassifier.IsAbsoluteFilePath(workingDirectory)) return ErrorInvalidParameter;

        string? parameters;
        try
        {
            parameters = arguments.Count > 0 ? CommandLineEncoder.EncodeArguments(arguments) : null;
        }
        catch (ArgumentException)
        {
            return ErrorInvalidParameter;
        }

        var info = new ShellExecuteInfo
        {
            Size = System.Runtime.InteropServices.Marshal.SizeOf<ShellExecuteInfo>(),
            Mask = SeeMaskNoCloseProcess | SeeMaskNoUi,
            Verb = "runas",
            File = executable,
            Parameters = parameters,
            Directory = workingDirectory.Length == 0 ? null : workingDirectory,
            Show = NativeMethods.SwShowNormal,
        };

        if (!NativeMethods.ShellExecuteExW(ref info)) return NativeMethods.Win32Error;
        if (info.Process != 0) NativeMethods.CloseHandle(info.Process);
        return 0;
    }
}
