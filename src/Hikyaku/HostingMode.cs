namespace Hikyaku;

/// <summary>
/// The command-line modes from docs/design.md section 9.
/// </summary>
public enum HostingMode
{
    Run,
    Setup,
    SetupAndRun,
    /// <summary>Removes Hikyaku's subscriptions, then exits, see docs/design.md section 4.6.</summary>
    Unsubscribe,
}

static class HostingModeParser
{
    static readonly Dictionary<string, HostingMode> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["--setup"] = HostingMode.Setup,
        ["--setup-and-run"] = HostingMode.SetupAndRun,
        ["--unsubscribe"] = HostingMode.Unsubscribe,
    };

    /// <summary>
    /// Returns the mode and the remaining arguments, which go to the host's configuration.
    /// </summary>
    public static (HostingMode Mode, string[] RemainingArgs) Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var commands = args.Where(Commands.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (commands.Count > 1)
        {
            throw new ArgumentException($"Use only one of {string.Join(", ", Commands.Keys)}, not {string.Join(" and ", commands)}.", nameof(args));
        }

        var mode = commands.Count == 1 ? Commands[commands[0]] : HostingMode.Run;
        return (mode, [.. args.Where(arg => !Commands.ContainsKey(arg))]);
    }
}
