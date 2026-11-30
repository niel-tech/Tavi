using Tavi.Core.Model;
using Tavi.Core.Validation;

namespace Tavi.Core.Launch;

public enum LaunchRoute
{
    /// <summary>CreateProcess with an explicit executable and a quoted command line.</summary>
    Process,
    /// <summary>ShellExecuteEx "open" for folders, files, URLs, RDP and shortcuts.</summary>
    ShellOpen,
    /// <summary>ShellExecuteEx "runas": UAC consent for an explicit executable.</summary>
    ShellRunAs,
    /// <summary>CreateProcessWithLogonW with LOGON_WITH_PROFILE: a full alternate identity.</summary>
    LogonWithProfile,
    /// <summary>
    /// CreateProcessWithLogonW starts this Tavi executable under the other account. That process only calls
    /// ShellExecuteEx "runas" on the planned target, so the UAC consent belongs to that account (docs/05).
    /// </summary>
    LogonElevated,
    /// <summary>CreateProcessWithLogonW with LOGON_NETCREDENTIALS_ONLY: local token unchanged, network identity changed.</summary>
    LogonNetworkOnly,
    /// <summary>The .lnk is resolved to its executable first; the Windows layer then plans the resolved target in the same mode.</summary>
    ResolveShortcut,
}

/// <param name="FileName">Executable for process routes; the item itself for ShellOpen.</param>
/// <param name="Arguments">Explicit argument list. Never a shell string.</param>
public sealed record LaunchPlan(
    Guid PinId,
    string DisplayName,
    ItemKind Kind,
    LaunchMode Mode,
    LaunchRoute Route,
    string FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    string? UsernameHint,
    bool NeedsCredentials)
{
    public string CommandLine => CommandLineEncoder.Encode(FileName, Arguments);
    public string Parameters => CommandLineEncoder.EncodeArguments(Arguments);
}

/// <param name="DefaultWorkingDirectory">A valid local directory used when the target is on a share and the identity is unchanged.</param>
/// <param name="PowerShellHostPath">Absolute path of the trusted local PowerShell host for .ps1 entries.</param>
public sealed record LaunchPlannerContext(string DefaultWorkingDirectory, string PowerShellHostPath);

public static class PlanErrors
{
    public const string Group = "group";
    public const string NotReviewed = "notReviewed";
    public const string UnsupportedMode = "unsupportedMode";
    public const string InvalidTarget = "invalidTarget";
}

/// <summary>Builds a typed <see cref="LaunchPlan"/> from a pin and the requested mode following the docs/05 matrix.</summary>
public static class LaunchPlanner
{
    public static Result<LaunchPlan> Build(Pin pin, LaunchMode? requestedMode, LaunchPlannerContext context)
    {
        if (pin.IsGroup) return Result<LaunchPlan>.Fail(PlanErrors.Group, "A group opens its popup; it is never launched.");
        if (pin.ReviewState == ReviewState.NeedsReview) return Result<LaunchPlan>.Fail(PlanErrors.NotReviewed, "This imported entry has not been reviewed yet.");

        var mode = requestedMode ?? pin.LaunchMode;
        if (!KindModes.IsAllowed(pin.Kind, mode))
            return Result<LaunchPlan>.Fail(PlanErrors.UnsupportedMode, $"{mode} is not available for {pin.Kind} entries. Use an explicit executable instead.");

        var validation = ConfigValidator.ValidatePin(pin with { LaunchMode = mode });
        if (!validation.IsValid) return Result<LaunchPlan>.Fail(PlanErrors.InvalidTarget, validation.Issues[0].Message);

        var target = pin.Target!;
        var identity = mode is LaunchMode.OtherUser or LaunchMode.OtherUserElevated or LaunchMode.NetworkOnly;
        LaunchPlan Plan(LaunchRoute route, string file, IReadOnlyList<string> args, string? cwd) =>
            new(pin.Id, pin.Name, pin.Kind, mode, route, file, args, cwd, pin.UsernameHint, identity);

        switch (pin.Kind)
        {
            case ItemKind.Executable:
                return Result<LaunchPlan>.Ok(Plan(ProcessRoute(mode), target, pin.Arguments, WorkingDirectory(pin, target, mode, context)));

            case ItemKind.Script:
                // The script runs in the trusted local host; no -ExecutionPolicy switch, so policy and MOTW are never bypassed.
                string[] hostArgs = ["-NoLogo", "-NoProfile", "-File", target];
                return Result<LaunchPlan>.Ok(Plan(ProcessRoute(mode), context.PowerShellHostPath, [.. hostArgs, .. pin.Arguments], WorkingDirectory(pin, target, mode, context)));

            case ItemKind.Shortcut:
                return Result<LaunchPlan>.Ok(mode == LaunchMode.Normal
                    ? Plan(LaunchRoute.ShellOpen, target, [], null)
                    : Plan(LaunchRoute.ResolveShortcut, target, [], null));

            default: // Folder, File, Url, Rdp: association route, Normal only (checked above).
                return Result<LaunchPlan>.Ok(Plan(LaunchRoute.ShellOpen, target, [], null));
        }
    }

    private static LaunchRoute ProcessRoute(LaunchMode mode) => mode switch
    {
        LaunchMode.Normal => LaunchRoute.Process,
        LaunchMode.Elevated => LaunchRoute.ShellRunAs,
        LaunchMode.OtherUser => LaunchRoute.LogonWithProfile,
        LaunchMode.OtherUserElevated => LaunchRoute.LogonElevated,
        LaunchMode.NetworkOnly => LaunchRoute.LogonNetworkOnly,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "No launch route for this mode."),
    };

    /// <summary>
    /// Explicit directory per mode: the configured one; else the target's folder for local files; for a share target the
    /// share folder when the identity changes (the alternate identity is the one expected to reach it) and the neutral
    /// local default otherwise, so a share is never the working directory of the user's own token.
    /// </summary>
    private static string WorkingDirectory(Pin pin, string target, LaunchMode mode, LaunchPlannerContext context)
    {
        if (pin.WorkingDirectory is { } configured) return configured;
        var folder = WindowsPath.GetDirectory(target);
        if (PathClassifier.Classify(target) == TargetKind.LocalAbsolute) return folder;
        return mode is LaunchMode.OtherUser or LaunchMode.OtherUserElevated or LaunchMode.NetworkOnly ? folder : context.DefaultWorkingDirectory;
    }
}
