using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class MetricLayersTests
{
    [Theory]
    [InlineData("/Angular/app.ts", MetricLayer.Frontend)]
    [InlineData("/apps/portal/aNgUlAr/src/app.ts", MetricLayer.Frontend)]
    [InlineData("/apps/angular-tools/app.cs", MetricLayer.Backend)]
    [InlineData("/apps/Angular", MetricLayer.Backend)]
    [InlineData(null, MetricLayer.Backend)]
    public void UsesWholeAngularFolderSegments(string? path, MetricLayer layer)
    {
        Assert.Equal(layer, MetricLayers.ForPath(path, new AzureDevOpsOptions().FrontendFolders));
    }

    [Fact]
    public void AcceptsConfiguredFoldersAndClassifiesPipelinesWithoutRepositoryNames()
    {
        Assert.Equal(MetricLayer.Frontend, MetricLayers.ForPath("/src/client/index.html", ["Angular", "Client"]));
        Assert.Equal(MetricLayer.Frontend, MetricLayers.ForBuild("Compile ANGULAR"));
        Assert.Equal(MetricLayer.Backend, MetricLayers.ForBuild("Pipeline API"));
        Assert.Equal(MetricLayer.Frontend, MetricLayers.ForDeploy(new(null, "entrega web", "PRD API", null)));
        Assert.Equal(MetricLayer.Frontend, MetricLayers.ForDeploy(new(null, "Entrega", "PRD Front", null)));
        Assert.Equal(MetricLayer.Backend, MetricLayers.ForDeploy(new(null, "Other pipeline", "prd api", null)));
    }
}
