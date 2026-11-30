using System.Text;
using Tavi.Core.Launch;

namespace Tavi.Core.Tests;

public class CommandLineEncoderTests
{
    /// <summary>Reference implementation of the MSVC argv rules (excluding argv[0]) used to verify the round trip.</summary>
    internal static List<string> Parse(string s)
    {
        var args = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\\')
            {
                var n = 0;
                while (i < s.Length && s[i] == '\\') { n++; i++; }
                hasToken = true;
                if (i < s.Length && s[i] == '"')
                {
                    sb.Append('\\', n / 2);
                    if (n % 2 == 1) sb.Append('"'); else inQuotes = !inQuotes;
                    i++;
                }
                else sb.Append('\\', n);
                continue;
            }

            if (c == '"') { inQuotes = !inQuotes; hasToken = true; i++; continue; }
            if ((c == ' ' || c == '\t') && !inQuotes)
            {
                if (hasToken) { args.Add(sb.ToString()); sb.Clear(); hasToken = false; }
                i++;
                continue;
            }

            sb.Append(c); hasToken = true; i++;
        }

        if (hasToken) args.Add(sb.ToString());
        return args;
    }
    public static TheoryData<string[]> Cases() => new()
    {
        new[] { "simple" },
        new[] { "with space", "second" },
        new[] { "" },
        new[] { "a", "", "b" },
        new[] { "quote\"inside" },
        new[] { "\"leading and trailing\"" },
        new[] { @"C:\Program Files\App\" },
        new[] { @"C:\path with space\\" },
        new[] { @"back\slash\ok" },
        new[] { @"ends\\\" },
        new[] { "tab\there" },
        new[] { "Üñïçödé 日本語 😀" },
        new[] { @"\\server\share\dir with space\" },
        new[] { "--flag=value with \"nested quote\" and trailing\\" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Encoded_arguments_round_trip(string[] args)
    {
        var line = CommandLineEncoder.EncodeArguments(args);
        Assert.Equal(args, Parse(line));
    }

    [Fact]
    public void Plain_argument_is_not_quoted() => Assert.Equal("plain", CommandLineEncoder.EncodeArgument("plain"));

    [Fact]
    public void Empty_argument_is_an_empty_pair_of_quotes() => Assert.Equal("\"\"", CommandLineEncoder.EncodeArgument(""));

    [Fact]
    public void Trailing_backslashes_are_doubled_before_the_closing_quote() =>
        Assert.Equal("\"a b\\\\\"", CommandLineEncoder.EncodeArgument(@"a b\"));

    [Fact]
    public void Executable_path_is_always_quoted_and_unc_is_kept()
    {
        Assert.Equal("\"\\\\server\\share\\a b\\t.exe\" x \"y z\"", CommandLineEncoder.Encode(@"\\server\share\a b\t.exe", ["x", "y z"]));
        Assert.Equal("\"C:\\t.exe\"", CommandLineEncoder.Encode(@"C:\t.exe", []));
    }

    [Fact]
    public void Nul_and_oversized_command_lines_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => CommandLineEncoder.EncodeArgument("a\0b"));
        Assert.Throws<ArgumentException>(() => CommandLineEncoder.Encode(@"C:\t.exe", [new string('x', 40000)]));
        Assert.Throws<ArgumentException>(() => CommandLineEncoder.Encode("C:\\a\"b.exe", []));
    }
}

