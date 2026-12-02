namespace Tavi.Windows.Dock;

/// <summary>
/// The marker file (<c>taskbar-state.json</c> in the Tavi data folder) exists exactly while Tavi has switched the taskbar's
/// auto-hide on for the taskbar-hidden mode. Whoever finds it, the dock host (orderly exit, next start) or the watcher
/// process after a forced end (<see cref="TaskbarWatchdog"/>), ends the regime through <see cref="Restore"/>, so there is
/// one restore path.
/// </summary>
internal static class TaskbarRecovery
{
    /// <summary>
    /// The value Tavi leaves behind. Leaving the taskbar-hidden mode always switches auto-hide off, also when it was on
    /// before Tavi changed it: the mode is documented as Tavi's own switch for auto-hide, and the user expects the check mark
    /// in the Windows settings to be gone afterwards (an earlier mode that needed it set by hand left it on). The price is
    /// that a user who keeps auto-hide on permanently loses that setting once the mode has been used; docs/04 states this.
    /// </summary>
    public const bool AutoHideAfterMode = false;

    /// <summary>False when the marker cannot be written; the caller then does not change the setting at all.</summary>
    public static bool WriteMarker(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"autoHideManagedByTavi\":true}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void DeleteMarker(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A leftover marker only repeats the restore.
        }
    }

    /// <summary>
    /// Switches auto-hide off, shows the taskbars and removes the marker. Without a marker Tavi has changed nothing, so
    /// nothing is touched. The content of the marker does not matter: an unreadable one, or one written by an earlier
    /// version with a stored value, ends the same way. Returns whether a marker was found.
    /// </summary>
    public static bool Restore(string markerPath, ITaskbarControl control)
    {
        if (!File.Exists(markerPath)) return false;
        control.SetAutoHide(AutoHideAfterMode);
        control.ShowBars();
        DeleteMarker(markerPath);
        return true;
    }
}
