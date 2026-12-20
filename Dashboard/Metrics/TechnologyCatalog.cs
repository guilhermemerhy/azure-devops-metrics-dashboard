using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Dashboard.Metrics;

public sealed class TechnologyCatalogEntry
{
    public string Name { get; set; } = "";
    public string[] Packages { get; set; } = [];
}

public sealed record TechnologyPackage(string Ecosystem, string Name, string? Version, string Path);
public sealed record TechnologyMatch(string Name, IReadOnlyList<TechnologyPackage> Packages);

internal sealed class TechnologyCatalog
{
    private static readonly TechnologyCatalogEntry[] Defaults =
    [
        new() { Name = "OpenTelemetry", Packages = ["OpenTelemetry*", "npm:@opentelemetry/*", "appsettings:OpenTelemetry"] },
        new() { Name = "MassTransit", Packages = ["MassTransit*"] },
        new() { Name = "Azure App Configuration", Packages =
            ["Microsoft.Extensions.Configuration.AzureAppConfiguration", "Microsoft.Azure.AppConfiguration.AspNetCore", "npm:@azure/app-configuration"] }
    ];

    private readonly Dictionary<string, HashSet<PackagePattern>> entries = new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<string> Names => entries.Keys;
    internal IReadOnlySet<string> AppSettingsKeys { get; }

    internal TechnologyCatalog(TechnologyOptions settings)
    {
        foreach (var entry in Defaults.Concat(settings.Catalog).Concat(Parse(settings.CompactCatalog)))
        {
            var name = entry.Name.Trim();
            if (name.Length == 0)
                continue;
            foreach (var pattern in entry.Packages.Select(PackagePattern.Parse).OfType<PackagePattern>())
            {
                if (!entries.TryGetValue(name, out var patterns))
                    entries.Add(name, patterns = []);
                patterns.Add(pattern);
            }
        }
        AppSettingsKeys = entries.Values.SelectMany(patterns => patterns).Where(pattern => pattern.Ecosystem == "appsettings")
            .Select(pattern => pattern.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<TechnologyCatalogEntry> Parse(string? value)
    {
        foreach (var entry in (value ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = entry.IndexOf('=');
            if (separator > 0)
                yield return new() { Name = entry[..separator], Packages = entry[(separator + 1)..]
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) };
        }
    }

    internal TechnologyMatch[] Match(IEnumerable<TechnologyPackage> packages)
    {
        var declarations = packages.Distinct().OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(package => package.Path, StringComparer.Ordinal).ToArray();
        return entries.Select(entry => new TechnologyMatch(entry.Key, declarations.Where(package =>
            entry.Value.Any(pattern => pattern.Matches(package))).ToArray())).Where(match => match.Packages.Count > 0).ToArray();
    }

    private sealed record PackagePattern(string Ecosystem, string Name, bool Prefix)
    {
        internal static PackagePattern? Parse(string value)
        {
            var parts = value.Trim().ToLowerInvariant().Split(':', 2);
            var ecosystem = parts.Length == 1 ? "nuget" : parts[0].Trim();
            var package = parts[^1].Trim();
            if (ecosystem == "appsettings")
                return package.Length > 0 ? new(ecosystem, package, false) : null;
            var prefix = package.EndsWith('*');
            var name = prefix ? package[..^1] : package;
            return ecosystem is "nuget" or "npm" && name.Length > 0 && !name.Contains('*') && !name.Any(char.IsWhiteSpace)
                && !name.Contains(':') ? new(ecosystem, name, prefix) : null;
        }

        internal bool Matches(TechnologyPackage package) => Ecosystem == package.Ecosystem && (Prefix
            ? package.Name.StartsWith(Name, StringComparison.OrdinalIgnoreCase)
            : package.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));
    }
}

internal static partial class TechnologyAnalysis
{
    internal static bool IsAppSettings(string name) => name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    internal static IEnumerable<TechnologyPackage> AppSettingsDeclarations(string content, string path, IReadOnlySet<string> keys)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(content), new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = int.MaxValue
        });
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.PropertyName && reader.GetString() is { } name && keys.Contains(name))
                found.Add(name);
        return found.Select(name => new TechnologyPackage("appsettings", name, null, path));
    }

    internal static IEnumerable<TechnologyPackage> NugetPackages(XDocument project, string path, bool central) =>
        project.Descendants().Where(element => element.Parent?.Name.LocalName == "ItemGroup"
            && element.Name.LocalName == (central ? "PackageVersion" : "PackageReference"))
            .Select(element => new TechnologyPackage("nuget",
                ((string?)element.Attribute("Include") ?? (central ? (string?)element.Attribute("Update") : null) ?? "").Trim(),
                LiteralVersion(Value(element, "VersionOverride") ?? Value(element, "Version")), path))
            .Where(package => package.Name.Length > 0 && !package.Name.Contains("$(", StringComparison.Ordinal));

    private static string? Value(XElement element, string name) => (string?)element.Attribute(name)
        ?? element.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value;

    private static string? LiteralVersion(string? version) => version?.Trim() is { Length: > 0 } value
        && !value.Contains("$(", StringComparison.Ordinal) ? value : null;

    internal static IEnumerable<TechnologyPackage> NpmPackages(JsonElement manifest, string path)
    {
        foreach (var section in new[] { "dependencies", "devDependencies", "optionalDependencies", "peerDependencies" })
        {
            var dependencies = Property(manifest, section);
            if (dependencies.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var dependency in dependencies.EnumerateObject())
                if (dependency.Value.GetStringOrNull() is { } version)
                    yield return new("npm", dependency.Name, version, path);
        }
    }
}
