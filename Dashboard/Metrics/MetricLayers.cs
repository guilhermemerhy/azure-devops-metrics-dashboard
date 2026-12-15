namespace Dashboard.Metrics;

public enum MetricLayer { Frontend, Backend }

public static class MetricLayers
{
    private static readonly string[] FrontendPipelineTerms = ["angular", "front", "web"];

    public static MetricLayer ForPath(string? path, IReadOnlyCollection<string> frontendFolders)
    {
        var segments = path?.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
        return segments.Take(segments.Length - 1)
            .Any(segment => frontendFolders.Contains(segment, StringComparer.OrdinalIgnoreCase))
            ? MetricLayer.Frontend : MetricLayer.Backend;
    }

    public static MetricLayer ForBuild(string? definition) =>
        IsFrontendPipeline(definition) ? MetricLayer.Frontend : MetricLayer.Backend;

    public static MetricLayer ForDeploy(DeploymentDetails? details) =>
        IsFrontendPipeline(details?.Definition) || IsFrontendPipeline(details?.Environment)
            ? MetricLayer.Frontend : MetricLayer.Backend;

    private static bool IsFrontendPipeline(string? name) =>
        name is not null && FrontendPipelineTerms.Any(term => name.Contains(term, StringComparison.OrdinalIgnoreCase));

    public static SourceData Select(SourceData data, IReadOnlySet<string> repositoryIds, MetricLayer layer, bool includeUnmapped)
    {
        bool InLayer(MetricLayer? assigned) => (assigned ?? MetricLayer.Backend) == layer;
        var knownIds = data.Repositories.Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var repositories = data.Repositories.Where(r => repositoryIds.Contains(r.Id)
            && (layer == MetricLayer.Backend || r.HasFrontend)).ToArray();
        var layerIds = repositories.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(
            repositories,
            data.PullRequests.Where(p => layerIds.Contains(p.RepositoryId) && InLayer(p.Layer)).ToArray(),
            layer == MetricLayer.Backend ? data.Pushes.Where(p => layerIds.Contains(p.RepositoryId)).ToArray() : [],
            data.Builds.Where(b => layerIds.Contains(b.RepositoryId) && InLayer(b.Layer)).ToArray(),
            data.Deployments.Where(d => InLayer(d.Layer) &&
                (d.RepositoryId is { } id && knownIds.Contains(id) ? layerIds.Contains(id) : includeUnmapped))
                .Select(d => d.RepositoryId is { } id && !knownIds.Contains(id) ? d with { RepositoryId = null } : d).ToArray(),
            data.ProductionEnvironmentFound);
    }
}
