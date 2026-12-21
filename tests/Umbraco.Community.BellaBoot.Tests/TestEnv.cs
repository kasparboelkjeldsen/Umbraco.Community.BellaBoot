using System.Text;

namespace Umbraco.Community.BellaBoot.Tests;

/// <summary>
/// Everything that touches process-global state (environment variables, Console.Out/Error, BELLADRIVE_HOME)
/// lives in this collection so xUnit never runs those tests in parallel.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GlobalStateCollection
{
    public const string Name = "GlobalState";
}

/// <summary>Sets environment variables for the lifetime of the scope and restores the originals on dispose.</summary>
public sealed class EnvScope : IDisposable
{
    public static readonly string[] ConnectionVars =
    [
        "UMBRACO_BASE_URL", "UMBRACO_CLIENT_ID", "UMBRACO_CLIENT_SECRET",
        "BELLADRIVE_PROFILE", "NODE_TLS_REJECT_UNAUTHORIZED",
    ];

    private readonly Dictionary<string, string?> _original = new();

    /// <summary>Points BELLADRIVE_HOME at a fresh temp dir (exposed as Home).</summary>
    public string Home { get; }

    public EnvScope(bool clearConnectionVars = false)
    {
        Home = Path.Combine(Path.GetTempPath(), "bellaboot-drive-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Home);
        Set("BELLADRIVE_HOME", Home);
        if (clearConnectionVars)
            foreach (var name in ConnectionVars) Set(name, null);
    }

    public void Set(string name, string? value)
    {
        if (!_original.ContainsKey(name)) _original[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        foreach (var (name, value) in _original) Environment.SetEnvironmentVariable(name, value);
        try { Directory.Delete(Home, recursive: true); } catch { /* best effort */ }
    }
}

public static class ConsoleCapture
{
    /// <summary>Runs the action with Console.Out / Console.Error redirected and returns what was written.</summary>
    public static (string Out, string Err) Run(Action action)
    {
        var origOut = Console.Out;
        var origErr = Console.Error;
        var o = new StringWriter(new StringBuilder());
        var e = new StringWriter(new StringBuilder());
        Console.SetOut(o);
        Console.SetError(e);
        try { action(); }
        finally
        {
            Console.SetOut(origOut);
            Console.SetError(origErr);
        }
        return (o.ToString(), e.ToString());
    }
}
