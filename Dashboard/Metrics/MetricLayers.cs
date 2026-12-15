namespace Dashboard.Metrics;

public enum MetricLayer { Frontend, Backend, Outros }

public sealed class RepositoryLayerRule
{
    public string Project { get; set; } = "";
    public MetricLayer Layer { get; set; } = MetricLayer.Outros;
    public Dictionary<string, MetricLayer> Paths { get; set; } = new();
    public Dictionary<string, MetricLayer> Builds { get; set; } = new();
    public Dictionary<string, MetricLayer> Releases { get; set; } = new();
    public Dictionary<string, MetricLayer> Environments { get; set; } = new();
}

public sealed record RepositoryScope(string Project, MetricLayer Layer, RepositoryLayerRule? Rule)
{
    public bool IsMonorepo => Rule?.Paths.Count > 0;

    public MetricLayer ForPath(string? path)
    {
        if (path is null || Rule is null)
            return MetricLayer.Outros;
        var normalized = "/" + path.Trim('/');
        return Rule.Paths.Select(pair => (Prefix: "/" + pair.Key.Trim().TrimEnd('*').Trim('/'), pair.Value))
            .Where(pair => pair.Prefix == "/" || normalized.Equals(pair.Prefix, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(pair.Prefix + "/", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(pair => pair.Prefix.Length).Select(pair => (MetricLayer?)pair.Value).FirstOrDefault()
            ?? MetricLayer.Outros;
    }

    public MetricLayer ForBuild(string? definition) => Find(Rule?.Builds, definition) ?? MetricLayer.Outros;
    public MetricLayer ForDeploy(DeploymentDetails? details) =>
        Find(Rule?.Releases, details?.Definition) ?? Find(Rule?.Environments, details?.Environment) ?? MetricLayer.Outros;

    private static MetricLayer? Find(Dictionary<string, MetricLayer>? rules, string? value) =>
        rules?.Where(pair => string.Equals(pair.Key, value, StringComparison.OrdinalIgnoreCase))
            .Select(pair => (MetricLayer?)pair.Value).FirstOrDefault();
}

public static class MetricLayers
{
    private static readonly (string Token, MetricLayer Layer)[] Naming =
    [
        ("frontend", MetricLayer.Frontend), ("front", MetricLayer.Frontend), ("web", MetricLayer.Frontend),
        ("ui", MetricLayer.Frontend), ("app", MetricLayer.Frontend),
        ("backend", MetricLayer.Backend), ("back", MetricLayer.Backend), ("api", MetricLayer.Backend),
        ("service", MetricLayer.Backend), ("svc", MetricLayer.Backend)
    ];

    public static RepositoryScope Resolve(Repository repo, AzureDevOpsOptions options)
    {
        var rule = options.RepositoryLayers.FirstOrDefault(pair =>
            string.Equals(pair.Key, repo.Name, StringComparison.OrdinalIgnoreCase)).Value;
        if (rule is not null)
            return new(string.IsNullOrWhiteSpace(rule.Project) ? repo.Name : rule.Project.Trim(), rule.Layer, rule);
        if (repo.Scope is { } scope)
            return scope;
        foreach (var (token, layer) in Naming)
            if (repo.Name.Length > token.Length + 1 && repo.Name.EndsWith("-" + token, StringComparison.OrdinalIgnoreCase))
                return new(repo.Name[..^(token.Length + 1)], layer, null);
        foreach (var (token, layer) in Naming)
            if (repo.Name.Length > token.Length + 1 && repo.Name.StartsWith(token + "-", StringComparison.OrdinalIgnoreCase))
                return new(repo.Name[(token.Length + 1)..], layer, null);
        return new(repo.Name, MetricLayer.Outros, null);
    }

    public static SourceData Select(SourceData data, IReadOnlyDictionary<string, RepositoryScope> scopes,
        IReadOnlySet<string> repositoryIds, MetricLayer layer, bool includeUnmapped)
    {
        bool Eligible(string id) => repositoryIds.Contains(id) && scopes.TryGetValue(id, out var scope)
            && (scope.IsMonorepo || scope.Layer == layer);
        MetricLayer ResolveLayer(string id, MetricLayer? assigned) =>
            scopes[id].IsMonorepo ? assigned ?? MetricLayer.Outros : scopes[id].Layer;
        return new(
            data.Repositories.Where(r => Eligible(r.Id)).ToArray(),
            data.PullRequests.Where(p => Eligible(p.RepositoryId) && ResolveLayer(p.RepositoryId, p.Layer) == layer).ToArray(),
            data.Pushes.Where(p => Eligible(p.RepositoryId) && ResolveLayer(p.RepositoryId, null) == layer).ToArray(),
            data.Builds.Where(b => Eligible(b.RepositoryId) && ResolveLayer(b.RepositoryId, b.Layer) == layer).ToArray(),
            data.Deployments.Where(d => d.RepositoryId is { } id && scopes.ContainsKey(id)
                ? Eligible(id) && ResolveLayer(id, d.Layer) == layer : includeUnmapped && layer == MetricLayer.Outros)
                .Select(d => d.RepositoryId is { } id && !scopes.ContainsKey(id) ? d with { RepositoryId = null } : d).ToArray(),
            data.ProductionEnvironmentFound);
    }
}
