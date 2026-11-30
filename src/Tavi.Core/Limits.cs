namespace Tavi.Core;

/// <summary>Hard limits from docs/06. They bound memory, UI work and the size of untrusted imports.</summary>
public static class Limits
{
    public const int MaxDepth = 8;
    public const int MaxEntries = 2000;
    public const int MaxWorkspaces = 64;
    public const int MaxNameLength = 200;
    public const int MaxTargetLength = 4096;
    public const int MaxArguments = 64;
    public const int MaxArgumentLength = 8192;
    /// <summary>CreateProcess limit for the command-line buffer, in characters excluding the terminator.</summary>
    public const int MaxCommandLineLength = 32766;
    public const int MaxUsernameHintLength = 256;
    public const int MaxFileBytes = 4 * 1024 * 1024;
    /// <summary>Largest stored window width or height in DIP; matches the validator and the JSON schema.</summary>
    public const int MaxPlacementDip = 20000;
}
