namespace Hikyaku;

/// <summary>
/// The command-line modes from docs/design.md section 9.
/// </summary>
public enum HostingMode
{
    Run,
    Setup,
    SetupAndRun,
}

static class HostingModeParser
{
    const string SetupCommand = "--setup";
    const string SetupAndRunCommand = "--setup-and-run";

    /// <summary>
    /// Returns the mode and the remaining arguments, which go to the host's configuration.
    /// </summary>
    public static (HostingMode Mode, string[] RemainingArgs) Parse(string[] args)
    {
        var setup = args.Contains(SetupCommand, StringComparer.OrdinalIgnoreCase);
        var setupAndRun = args.Contains(SetupAndRunCommand, StringComparer.OrdinalIgnoreCase);

        if (setup && setupAndRun)
        {
            throw new ArgumentException($"Use either {SetupCommand} or {SetupAndRunCommand}, not both.", nameof(args));
        }

        var mode = setup ? HostingMode.Setup : setupAndRun ? HostingMode.SetupAndRun : HostingMode.Run;
        var remaining = args
            .Where(arg => !arg.Equals(SetupCommand, StringComparison.OrdinalIgnoreCase) && !arg.Equals(SetupAndRunCommand, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return (mode, remaining);
    }
}
