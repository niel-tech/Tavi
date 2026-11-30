using System.Globalization;
using System.Resources;
using Tavi.Core;

namespace Tavi.App.Infrastructure;

/// <summary>
/// UI strings from Resources/Strings*.resx (English neutral, German satellite). The configured language ("system", "en",
/// "de") is applied once at start and when the setting changes; windows read strings when they build their content.
/// A missing key shows the key itself, which makes gaps visible during testing instead of silently empty.
/// </summary>
internal static class Loc
{
    private static readonly ResourceManager Resources = new("Tavi.App.Resources.Strings", typeof(Loc).Assembly);
    private static CultureInfo _culture = CultureInfo.CurrentUICulture;

    public static event EventHandler? LanguageChanged;

    public static void Apply(string language)
    {
        var culture = language switch
        {
            "en" => CultureInfo.GetCultureInfo("en"),
            "de" => CultureInfo.GetCultureInfo("de"),
            _ => CultureInfo.InstalledUICulture,
        };
        if (Equals(culture, _culture)) return;
        _culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key)
    {
        try
        {
            return Resources.GetString(key, _culture) ?? key;
        }
        catch (MissingManifestResourceException)
        {
            // A broken resource set must never prevent the dock from starting; the key is shown instead.
            return key;
        }
    }

    public static string Format(string key, params object[] args) => string.Format(_culture, Get(key), args);

    /// <summary>Localized, user-facing text for a launch result. Detail text from Windows is appended only when it adds information.</summary>
    public static string Describe(LaunchResult result)
    {
        var key = result.Outcome switch
        {
            LaunchOutcome.Cancelled => "launch.cancelled",
            LaunchOutcome.Activated => "launch.activated",
            LaunchOutcome.Unverified when result.Placement == PlacementStatus.Unverified => "launch.placementUnverified",
            LaunchOutcome.Unverified => "launch.unverified",
            LaunchOutcome.Started => "launch.started",
            _ => "launch.error." + result.Error,
        };
        var text = Get(key);
        text = text == key ? result.Message : text;
        // An unknown failure says nothing by itself; the Windows code is the only lead the user can report.
        return result.Error == LaunchErrorCode.Unknown && result.NativeError is { } native
            ? text + " " + Format("launch.nativeCode", native, unchecked((uint)native).ToString("X8", CultureInfo.InvariantCulture))
            : text;
    }
}
