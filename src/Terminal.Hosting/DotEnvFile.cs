using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Memory;

namespace Terminal.Hosting;

public static class DotEnvFile
{
    public const string FileName = ".env";

    // Provider keys live in the shared .env but only the market worker may read them (plan-00 §12).
    public static readonly IReadOnlyList<string> WorkerOnlyKeyPrefixes = ["Alpaca__", "Apinoktam__"];

    public static IEnumerable<KeyValuePair<string, string>> Parse(IEnumerable<string> lines)
    {
        var lineNumber = 0;
        foreach (var rawLine in lines)
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                // The line content is deliberately left out: it may hold a secret.
                throw new FormatException($"{FileName} line {lineNumber} is not in KEY=VALUE form.");
            }

            yield return new(line[..separator].Trim(), Unquote(line[(separator + 1)..].Trim()));
        }
    }

    public static string? FindUpwards(string startDirectory)
    {
        for (var directory = new DirectoryInfo(startDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static IConfigurationBuilder AddDotEnvFile(
        this IConfigurationBuilder builder,
        string startDirectory,
        IReadOnlyList<string> excludedKeyPrefixes)
    {
        if (FindUpwards(startDirectory) is not { } path)
        {
            return builder;
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in Parse(File.ReadLines(path)))
        {
            if (!excludedKeyPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                values[key.Replace("__", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal)] = value;
            }
        }

        InsertBeforeEnvironmentVariables(builder.Sources, new MemoryConfigurationSource { InitialData = values });
        return builder;
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0] ? value[1..^1] : value;

    // Real environment variables and command-line arguments keep precedence over the file.
    private static void InsertBeforeEnvironmentVariables(IList<IConfigurationSource> sources, IConfigurationSource source)
    {
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            {
                sources.Insert(i, source);
                return;
            }
        }

        sources.Add(source);
    }
}
