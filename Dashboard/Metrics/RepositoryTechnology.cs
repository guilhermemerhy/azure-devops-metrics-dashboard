using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Dashboard.Metrics;

public sealed class TechnologyOptions
{
    public int RefreshHours { get; set; } = 6;
    public int LookbackDays { get; set; } = 90;
    public int MaxProjectsPerRepository { get; set; } = 30;
    public int MaxOtherManifestsPerRepository { get; set; } = 20;
    public int MaxAppSettingsPerRepository { get; set; } = 20;
    public int MaxManifestBytes { get; set; } = 2 * 1024 * 1024;
    public TechnologyCatalogEntry[] Catalog { get; set; } = [];
    internal string? CompactCatalog { get; set; }
    public Dictionary<string, DateOnly> DotNetEndOfSupport { get; set; } = new()
    {
        ["2.1"] = new(2021, 8, 21), ["3.0"] = new(2020, 3, 3), ["3.1"] = new(2022, 12, 13),
        ["5.0"] = new(2022, 5, 10), ["6.0"] = new(2024, 11, 12), ["7.0"] = new(2024, 5, 14),
        ["8.0"] = new(2026, 11, 10), ["9.0"] = new(2026, 11, 10), ["10.0"] = new(2028, 11, 14)
    };
    public Dictionary<string, DateOnly> AngularEndOfSupport { get; set; } = new()
    {
        ["20"] = new(2026, 11, 30), ["21"] = new(2027, 6, 30), ["22"] = new(2028, 6, 30)
    };
}

public enum BranchingModel { Undefined, TrunkBased, GitFlow }
public enum TechnologySupport { Unknown, Supported, Ended, Framework, Standard }
[Flags]
public enum PipelineType { None = 0, Yaml = 1, Classic = 2, Mixed = Yaml | Classic }
public sealed record TechnologyDelivery(PipelineType Pipelines, IReadOnlyList<string> KubernetesSignals, bool DefinitionsIncomplete = false)
{
    public bool Kubernetes => KubernetesSignals.Count > 0;
    public IReadOnlyList<string> KubernetesReadNotes { get; init; } = [];
}

public sealed record TechnologyVersion(string Value, TechnologySupport Support);
public sealed record BranchingSignals(BranchingModel Model, string? DefaultBranch, int? DevelopBranches, int? StagingBranches, int? ReleaseBranches,
    int? HotfixBranches, int? FeatureBranches, int? Completed, double? TrunkPercent, double? IntegrationPercent,
    double? MedianHours, int LifetimeSamples);
public sealed record RepositoryTechnology(string Id, string Name, string? Url, BranchingSignals Branching,
    IReadOnlyList<TechnologyVersion> Frameworks, IReadOnlyList<TechnologyVersion> Sdks, IReadOnlyList<TechnologyVersion> Images,
    IReadOnlyList<TechnologyVersion> Angular, bool ManifestIncomplete, TechnologyDelivery Delivery)
{
    public IEnumerable<TechnologyVersion> Versions => Frameworks.Concat(Sdks).Concat(Images).Concat(Angular);
    public IReadOnlyList<TechnologyMatch> Technologies { get; init; } = [];
}

internal static partial class TechnologyAnalysis
{
    internal sealed record Merge(string? Source, string? Target, DateTimeOffset Created, DateTimeOffset Closed);

    internal static string? BranchName(string? reference) =>
        reference?.StartsWith("refs/heads/", StringComparison.OrdinalIgnoreCase) == true ? reference[11..] : reference;

    internal static BranchingSignals Branching(string? defaultRef, IEnumerable<string>? refs, IReadOnlyList<Merge>? merges)
    {
        var main = BranchName(defaultRef);
        var names = refs?.Select(BranchName).OfType<string>().ToArray();
        static bool Equal(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static bool Develop(string? name) => Equal(name, "develop") || Equal(name, "development");
        static bool Prefix(string? name, string prefix) => name?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true;
        static bool Staging(string? name) => Equal(name, "staging");
        static bool Release(string? name) => Equal(name, "release") || Prefix(name, "release/");
        static bool Integration(string? name) => Develop(name) || Staging(name) || Release(name);
        bool Trunk(string? name) => name is not null && !Integration(name)
            && (Equal(name, main) || Equal(name, "main") || Equal(name, "master"));

        var total = merges?.Count;
        double? trunkPercent = total > 0 ? 100d * merges!.Count(merge => Trunk(BranchName(merge.Target))) / total : null;
        double? integrationPercent = total > 0 ? 100d * merges!.Count(merge => Integration(BranchName(merge.Target))) / total : null;
        var lifetimes = merges?.Where(merge => BranchName(merge.Source) is { Length: > 0 } source && !Trunk(source)
                && !Integration(source) && !Prefix(source, "hotfix/") && merge.Created != default && merge.Closed >= merge.Created)
            .Select(merge => (merge.Closed - merge.Created).TotalHours).Order().ToArray() ?? [];
        var middle = lifetimes.Length / 2;
        double? median = lifetimes.Length == 0 ? null : (lifetimes[middle] + lifetimes[(lifetimes.Length - 1) / 2]) / 2;
        var develop = names?.Count(Develop);
        var staging = names?.Count(Staging);
        var releases = names?.Count(Release);
        var model = names is null ? BranchingModel.Undefined
            : develop > 0 || staging > 0 || releases > 0 ? BranchingModel.GitFlow : BranchingModel.TrunkBased;
        return new(model, main, develop, staging, releases, names?.Count(name => Prefix(name, "hotfix/")),
            names?.Count(name => Prefix(name, "feature/")), total, trunkPercent, integrationPercent, median, lifetimes.Length);
    }

    internal static string[] Frameworks(string content) => Frameworks(ProjectXml(content));

    internal static XDocument ProjectXml(string content)
    {
        using var text = new StringReader(content);
        using var reader = XmlReader.Create(text, new() { DtdProcessing = DtdProcessing.Prohibit });
        return XDocument.Load(reader);
    }

    internal static string[] Frameworks(XDocument project) =>
        project.Descendants()
            .Where(element => element.Name.LocalName is "TargetFramework" or "TargetFrameworks" or "TargetFrameworkVersion")
            .SelectMany(element => element.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(tfm => element.Name.LocalName == "TargetFrameworkVersion" && tfm.StartsWith('v') ? $".NET Framework {tfm[1..]}" : tfm))
            .Where(tfm => !tfm.Contains("$(", StringComparison.Ordinal)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static string? Sdk(string content)
    {
        using var json = JsonDocument.Parse(content, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return Property(Property(json.RootElement, "sdk"), "version").GetStringOrNull();
    }

    internal static string[] Images(string content) => DotNetImage().Matches(content)
        .Select(match => match.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static string? AngularRange(string content)
    {
        using var json = JsonDocument.Parse(content);
        return AngularRange(json.RootElement);
    }

    internal static string? AngularRange(JsonElement manifest) =>
        Property(Property(manifest, "dependencies"), "@angular/core").GetStringOrNull()
        ?? Property(Property(manifest, "devDependencies"), "@angular/core").GetStringOrNull();

    internal static string? AngularResolved(string content)
    {
        using var json = JsonDocument.Parse(content);
        return Property(Property(Property(json.RootElement, "packages"), "node_modules/@angular/core"), "version").GetStringOrNull()
            ?? Property(Property(Property(json.RootElement, "dependencies"), "@angular/core"), "version").GetStringOrNull();
    }

    internal static TechnologyVersion DotNetVersion(string value, string version, TechnologyOptions settings, DateOnly today)
    {
        var lower = version.ToLowerInvariant();
        var support = lower.StartsWith("netstandard") ? TechnologySupport.Standard
            : lower.StartsWith(".net framework") || FrameworkTfm().IsMatch(lower) ? TechnologySupport.Framework
            : VersionFamily().Match(lower) is { Success: true } match
                ? Support(settings.DotNetEndOfSupport, match.Groups[1].Value, today) : TechnologySupport.Unknown;
        return new(value, support);
    }

    internal static TechnologyVersion AngularVersion(string range, string? resolved, TechnologyOptions settings, DateOnly today)
    {
        var version = SimpleAngularRange().Match(resolved ?? range);
        var key = version.Success ? version.Groups[1].Value : null;
        var support = key is null ? TechnologySupport.Unknown : Support(settings.AngularEndOfSupport, key, today);
        if (support == TechnologySupport.Unknown && int.TryParse(key, CultureInfo.InvariantCulture, out var major)
            && major is >= 2 and < 20 && today > new DateOnly(2026, 11, 30))
            support = TechnologySupport.Ended;
        return new(resolved is null || resolved == range ? range : $"{resolved} ({range})", support);
    }

    private static TechnologySupport Support(Dictionary<string, DateOnly> dates, string version, DateOnly today) =>
        !dates.TryGetValue(version, out var end) ? TechnologySupport.Unknown
            : today > end ? TechnologySupport.Ended : TechnologySupport.Supported;

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? GetStringOrNull(this JsonElement element) => element.ValueKind == JsonValueKind.String
        && element.GetString() is { Length: > 0 } text ? text : null;

    [GeneratedRegex(@"^\s*FROM[ \t]+(?:--platform=\S+[ \t]+)?mcr\.microsoft\.com/dotnet/((?:sdk|aspnet|runtime(?:-deps)?):[^\s@]+)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DotNetImage();
    [GeneratedRegex(@"^net(?:[1-4]\d{1,2}|[1-4]\.\d+)(?:$|-)")]
    private static partial Regex FrameworkTfm();
    [GeneratedRegex(@"^(?:net(?:coreapp)?)?(\d+\.\d+)(?:[.\-]|$)")]
    private static partial Regex VersionFamily();
    [GeneratedRegex(@"^\s*[~^]?(\d+)(?:\.(?:\d+|[xX*])){0,2}(?:-[\w.-]+)?\s*$")]
    private static partial Regex SimpleAngularRange();
}
