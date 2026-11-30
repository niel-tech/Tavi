using System.Text;

namespace Tavi.Core.Launch;

/// <summary>
/// Encodes an argument list into a single Windows command line that <c>CommandLineToArgvW</c> and the MSVC runtime
/// parse back into exactly the same arguments. Arguments are never concatenated into cmd.exe or PowerShell -Command.
/// </summary>
public static class CommandLineEncoder
{
    public static string EncodeArgument(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        if (argument.Contains('\0')) throw new ArgumentException("Arguments must not contain NUL.", nameof(argument));
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return argument;

        var sb = new StringBuilder(argument.Length + 2).Append('"');
        for (var i = 0; i < argument.Length; i++)
        {
            var backslashes = 0;
            while (i < argument.Length && argument[i] == '\\') { backslashes++; i++; }

            if (i == argument.Length)
            {
                // Trailing backslashes precede the closing quote and must be doubled.
                sb.Append('\\', backslashes * 2);
                break;
            }

            if (argument[i] == '"') sb.Append('\\', (backslashes * 2) + 1).Append('"');
            else sb.Append('\\', backslashes).Append(argument[i]);
        }

        return sb.Append('"').ToString();
    }

    /// <summary>Arguments only, without the program name. Used for ShellExecuteEx lpParameters.</summary>
    public static string EncodeArguments(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(EncodeArgument));

    /// <summary>Program path (always quoted so spaces and UNC paths are safe) followed by the arguments.</summary>
    public static string Encode(string executablePath, IEnumerable<string> arguments)
    {
        if (executablePath.Contains('\0') || executablePath.Contains('"')) throw new ArgumentException("Invalid executable path.", nameof(executablePath));
        var args = EncodeArguments(arguments);
        var line = args.Length == 0 ? $"\"{executablePath}\"" : $"\"{executablePath}\" {args}";
        if (line.Length > Limits.MaxCommandLineLength) throw new ArgumentException("The command line is too long.", nameof(arguments));
        return line;
    }
}
