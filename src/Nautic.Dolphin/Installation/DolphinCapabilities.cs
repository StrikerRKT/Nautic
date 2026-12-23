using Nautic.Dolphin.Processes;

namespace Nautic.Dolphin.Installation;

public enum DolphinCompatibility
{
    Tested,

    Untested,

    Unsupported,
}

public sealed record DolphinCapabilities(
    DolphinVersion? Version,
    DolphinCompatibility Compatibility,
    bool ToolHeaderJson,
    bool ToolExtractSingle,
    IReadOnlyList<string> Problems)
{
    public bool CanRun => Compatibility != DolphinCompatibility.Unsupported;
}

public sealed record DolphinProbeAnswers(
    [property: System.Text.Json.Serialization.JsonPropertyName("version")] string? Version,
    [property: System.Text.Json.Serialization.JsonPropertyName("headerHelp")] string? HeaderHelp,
    [property: System.Text.Json.Serialization.JsonPropertyName("extractHelp")] string? ExtractHelp)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsComplete =>
        ExitedCleanly && Version is not null && HeaderHelp is { Length: > 0 } && ExtractHelp is { Length: > 0 } && DolphinVersion.Parse(Version) is not null;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ExitedCleanly { get; init; } = true;
}

public sealed class DolphinVersionProbe(IProcessRunner runner)
{
    public static IReadOnlySet<string> TestedVersions { get; } = new HashSet<string>(["2609b"], StringComparer.Ordinal);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<DolphinProbeAnswers> AskAsync(DolphinInstallation installation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installation);
        var version = await runner.RunAsync(new ProcessRequest(installation.ExecutablePath, ["--version"], Timeout), cancellationToken).ConfigureAwait(false);
        var header = await runner.RunAsync(new ProcessRequest(installation.DolphinToolPath, ["header", "-h"], Timeout), cancellationToken).ConfigureAwait(false);
        var extract = await runner.RunAsync(new ProcessRequest(installation.DolphinToolPath, ["extract", "-h"], Timeout), cancellationToken).ConfigureAwait(false);
        return new DolphinProbeAnswers(Text(version, stdoutOnly: true), Text(header), Text(extract))
        {
            ExitedCleanly = version.Succeeded && header.Succeeded && extract.Succeeded,
        };

        static string? Text(ProcessResult result, bool stdoutOnly = false) =>
            result.TimedOut ? null : stdoutOnly ? result.StandardOutput : result.StandardOutput + result.StandardError;
    }

    public static DolphinCapabilities Interpret(DolphinProbeAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var problems = new List<string>();
        var version = answers.Version is null ? null : DolphinVersion.Parse(answers.Version);
        if (version is null)
        {
            problems.Add(answers.Version is null ? "Dolphin.exe --version timed out." : "Dolphin.exe --version returned an unrecognised version.");
        }

        bool headerJson = HelpContains(answers.HeaderHelp, HeaderOptions);
        bool extractSingle = HelpContains(answers.ExtractHelp, ExtractOptions);
        if (!headerJson)
        {
            problems.Add("DolphinTool does not support 'header --json'.");
        }

        if (!extractSingle)
        {
            problems.Add("DolphinTool does not support 'extract --single --quiet'.");
        }

        return new DolphinCapabilities(version, Classify(version, headerJson && extractSingle, problems), headerJson, extractSingle, problems);
    }

    public static DolphinCompatibility Classify(DolphinVersion? version, bool toolOk, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (!toolOk)
        {
            return DolphinCompatibility.Unsupported;
        }

        if (version is not null && TestedVersions.Contains(version.Text))
        {
            return DolphinCompatibility.Tested;
        }

        if (version is not null)
        {
            problems.Add($"Dolphin {version} has not been tested with Nautic.");
        }

        return DolphinCompatibility.Untested;
    }

    private static readonly string[] HeaderOptions = ["--json", "--input"];

    private static readonly string[] ExtractOptions = ["--single", "--output", "--quiet"];

    private static bool HelpContains(string? help, string[] options) =>
        help is not null && options.All(o => help.Contains(o, StringComparison.Ordinal));
}
