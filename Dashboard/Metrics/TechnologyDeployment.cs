namespace Dashboard.Metrics;

internal static partial class TechnologyAnalysis
{
    private static readonly Dictionary<Guid, string> KubernetesTaskIds = new()
    {
        [new("CBC316A2-586F-4DEF-BE79-488A1F503564")] = "Kubernetes",
        [new("DEE316A2-586F-4DEF-BE79-488A1F503DFE")] = "KubernetesManifest",
        [new("AFA7D54D-537B-4DC8-B60A-E0EEEA2C9A87")] = "HelmDeploy"
    };

    internal static bool IsPipelineYaml(string path) =>
        (Path.GetExtension(path).ToLowerInvariant() is ".yaml" or ".yml")
        && Path.GetFileName(path).StartsWith("azure-pipelines", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDockerfile(string path) =>
        Path.GetFileName(path).StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase);

    internal static string? KubernetesReleaseTask(Guid? id, string? name) =>
        id is { } taskId && KubernetesTaskIds.TryGetValue(taskId, out var task) ? task
        : KubernetesTaskIds.Values.FirstOrDefault(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
}
