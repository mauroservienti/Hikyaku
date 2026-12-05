using System.Collections;
using Microsoft.Extensions.Configuration;

namespace Hikyaku.Configuration;

/// <summary>
/// Maps <c>HIKYAKU_</c> environment variables to the <c>Hikyaku</c> section, using single underscores as separators,
/// e.g. <c>HIKYAKU_DATABASE_CONNECTIONSTRING</c> to <c>Hikyaku:Database:ConnectionString</c>.
/// A <c>_FILE</c> suffix reads the value from the named file, for Docker and Kubernetes secrets.
/// </summary>
sealed class HikyakuEnvironmentVariablesSource(IDictionary? variables = null) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new HikyakuEnvironmentVariablesProvider(variables);
}

sealed class HikyakuEnvironmentVariablesProvider(IDictionary? variables) : ConfigurationProvider
{
    const string Prefix = "HIKYAKU_";
    const string FileSuffix = "_FILE";

    public override void Load()
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Key, string Path)>();

        foreach (DictionaryEntry entry in variables ?? Environment.GetEnvironmentVariables())
        {
            var name = (string)entry.Key;
            if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = entry.Value as string;
            if (name.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase))
            {
                files.Add((ToKey(name[..^FileSuffix.Length]), value ?? ""));
                continue;
            }

            data[ToKey(name)] = value;
        }

        foreach (var (key, path) in files)
        {
            if (data.ContainsKey(key))
            {
                throw new InvalidOperationException($"Both {ToVariable(key)} and {ToVariable(key)}{FileSuffix} are set. Set only one of them.");
            }

            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"{ToVariable(key)}{FileSuffix} points to '{path}', which doesn't exist.");
            }

            data[key] = File.ReadAllText(path).TrimEnd('\r', '\n');
        }

        Data = data;
    }

    static string ToKey(string variable) =>
        HikyakuSettings.SectionName + ConfigurationPath.KeyDelimiter + variable[Prefix.Length..].Replace("_", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal);

    static string ToVariable(string key) => key.Replace(ConfigurationPath.KeyDelimiter, "_", StringComparison.Ordinal).ToUpperInvariant();
}
