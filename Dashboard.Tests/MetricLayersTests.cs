using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class MetricLayersTests
{
    [Theory]
    [InlineData("checkout-WEB", "checkout", MetricLayer.Frontend)]
    [InlineData("checkout-api", "checkout", MetricLayer.Backend)]
    [InlineData("ui-checkout", "checkout", MetricLayer.Frontend)]
    [InlineData("svc-checkout", "checkout", MetricLayer.Backend)]
    [InlineData("deployment", "deployment", MetricLayer.Outros)]
    public void UsesRepositoryNamingWhenNoRuleExists(string name, string project, MetricLayer layer)
    {
        var scope = MetricLayers.Resolve(new("repo", name), new());
        Assert.Equal(project, scope.Project);
        Assert.Equal(layer, scope.Layer);
    }

    [Fact]
    public void ExplicitRulesOverrideNamingAndPreferTheMostSpecificPathOrReleaseDefinition()
    {
        var rule = new RepositoryLayerRule
        {
            Project = "Checkout",
            Layer = MetricLayer.Frontend,
            Paths = new() { ["/src"] = MetricLayer.Backend, ["/src/Web/**"] = MetricLayer.Frontend },
            Releases = new() { ["Entrega Web"] = MetricLayer.Frontend },
            Environments = new() { ["PRD API"] = MetricLayer.Backend }
        };
        var scope = MetricLayers.Resolve(new("repo", "custom-api"), new() { RepositoryLayers = new() { ["CUSTOM-API"] = rule } });
        Assert.Equal("Checkout", scope.Project);
        Assert.Equal(MetricLayer.Frontend, scope.Layer);
        Assert.Equal(MetricLayer.Frontend, scope.ForPath("/src/web/index.html"));
        Assert.Equal(MetricLayer.Backend, scope.ForPath("/src/webhooks/hook.cs"));
        Assert.Equal(MetricLayer.Outros, scope.ForPath("/src-legacy/index.html"));
        Assert.Equal(MetricLayer.Frontend, scope.ForDeploy(new(null, "entrega web", "PRD API", null)));
        Assert.Equal(MetricLayer.Backend, scope.ForDeploy(new(null, "Other pipeline", "prd api", null)));
    }
}
