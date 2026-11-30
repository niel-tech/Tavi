using System.Security.Principal;
using System.Text.Json;

// Usage: Tavi.TestTarget [--report <file>] [--probe <path>] [--wait] [--sleep <seconds>] [other arguments are echoed]
// The report never contains secrets; it exists to prove which identity and token a launch produced.

string? reportPath = null, probePath = null;
var wait = false;
var sleep = 0;
var echoed = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--report" when i + 1 < args.Length: reportPath = args[++i]; break;
        case "--probe" when i + 1 < args.Length: probePath = args[++i]; break;
        case "--wait": wait = true; break;
        case "--sleep" when i + 1 < args.Length && int.TryParse(args[i + 1], out var s): sleep = s; i++; break;
        default: echoed.Add(args[i]); break;
    }
}

using var identity = WindowsIdentity.GetCurrent();
var principal = new WindowsPrincipal(identity);
var report = new Dictionary<string, object?>
{
    ["user"] = identity.Name,
    ["sid"] = identity.User?.Value,
    // With UAC a filtered token has the Administrators group as deny-only, so IsInRole is true only for an elevated token.
    ["isElevated"] = principal.IsInRole(WindowsBuiltInRole.Administrator),
    ["processId"] = Environment.ProcessId,
    ["workingDirectory"] = Environment.CurrentDirectory,
    ["commandLineArguments"] = echoed,
    ["sessionId"] = System.Diagnostics.Process.GetCurrentProcess().SessionId,
    ["machine"] = Environment.MachineName,
};

if (probePath is not null)
{
    // Reports what THIS process identity can do with the path: this is how network-only credentials are observed.
    try
    {
        report["probe"] = new { path = probePath, exists = Directory.Exists(probePath) || File.Exists(probePath), error = (string?)null };
    }
    catch (Exception ex)
    {
        report["probe"] = new { path = probePath, exists = false, error = ex.GetType().Name + ": " + ex.Message };
    }
}

var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
if (reportPath is not null) File.WriteAllText(reportPath, json);
Console.WriteLine(json);
if (sleep > 0) Thread.Sleep(TimeSpan.FromSeconds(sleep));
if (wait)
{
    Console.WriteLine("Press Enter to close.");
    Console.ReadLine();
}

return 0;
