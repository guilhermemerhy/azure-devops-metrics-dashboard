using System.Text.RegularExpressions;

namespace Dashboard.Metrics;

internal static partial class TechnologyAnalysis
{
    private static readonly string[] KubernetesDirectories = ["k8s", "kubernetes", "manifests", "deploy", "helm", "charts"];
    private static readonly string[] KubernetesConfigNames = ["Chart", "kustomization", "skaffold"];
    private static readonly Dictionary<Guid, string> KubernetesTaskIds = new()
    {
        [new("CBC316A2-586F-4DEF-BE79-488A1F503564")] = "Kubernetes",
        [new("DEE316A2-586F-4DEF-BE79-488A1F503DFE")] = "KubernetesManifest",
        [new("AFA7D54D-537B-4DC8-B60A-E0EEEA2C9A87")] = "HelmDeploy"
    };

    internal static bool IsPipelineYaml(string path) =>
        IsYaml(path) && Path.GetFileName(path).StartsWith("azure-pipelines", StringComparison.OrdinalIgnoreCase);

    internal static bool IsKubernetesConfig(string path) =>
        IsYaml(path) && KubernetesConfigNames.Contains(Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);

    internal static bool IsKubernetesManifestCandidate(string path) =>
        IsYaml(path) && (path.Trim('/').IndexOf('/') < 0 || path.Split('/').SkipLast(1)
            .Any(segment => KubernetesDirectories.Contains(segment, StringComparer.OrdinalIgnoreCase)));

    private static bool IsYaml(string path) => Path.GetExtension(path).ToLowerInvariant() is ".yaml" or ".yml";

    internal static bool IsKubernetesManifest(string content)
    {
        using var reader = new StringReader(content);
        var api = false;
        var workload = false;
        while (reader.ReadLine() is { } line)
        {
            if (YamlBoundary().IsMatch(line))
                api = workload = false;
            else
            {
                api |= KubernetesApi().IsMatch(line);
                workload |= KubernetesKind().IsMatch(line);
                if (api && workload) return true;
            }
        }
        return false;
    }

    internal static IEnumerable<string> KubernetesPipelineTasks(string content) =>
        YamlKubernetesTask().Matches(content).Select(match => match.Groups["task"].Value).Distinct(StringComparer.OrdinalIgnoreCase);

    internal static string? KubernetesReleaseTask(Guid? id, string? name) =>
        id is { } taskId && KubernetesTaskIds.TryGetValue(taskId, out var task) ? task
        : KubernetesTaskIds.Values.FirstOrDefault(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^(?:---|\.\.\.)(?:\s*(?:#.*)?)$")]
    private static partial Regex YamlBoundary();

    [GeneratedRegex("""^apiVersion:[ \t]+['"]?(?:(?:apps|extensions)/)?v\d+(?:alpha\d+|beta\d+)?['"]?[ \t]*(?:#.*)?$""")]
    private static partial Regex KubernetesApi();

    [GeneratedRegex("""^kind:[ \t]+['"]?(?:Deployment|StatefulSet|Service)['"]?[ \t]*(?:#.*)?$""")]
    private static partial Regex KubernetesKind();

    [GeneratedRegex("""^[ \t]*-[ \t]*task:[ \t]+['"]?(?<task>KubernetesManifest|Kubernetes|HelmDeploy)@\d+['"]?[ \t]*(?:#[^\r\n]*)?\r?$""",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YamlKubernetesTask();
}
