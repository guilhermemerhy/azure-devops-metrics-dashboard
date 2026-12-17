using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dashboard.FeatureFlags;
using Dashboard.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dashboard.Tests;

public sealed class NewTabLinkTests
{
    [Fact]
    public async Task PagesAndSnapshotFragmentsOpenLinksInNewTabs()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(DemoMetricsSource).Assembly.GetName().Name
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddRazorPages();
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<BackgroundMetrics>();
        builder.Services.AddSingleton<DemoFeatureFlagSource>();
        builder.Services.AddSingleton<IFeatureFlagSource, DemoFlagsWithLinks>();
        builder.Services.AddSingleton<IMetricsSource, DemoMetricsSource>();
        builder.Services.Configure<AzureDevOpsOptions>(options => options.DemoMode = true);

        await using var app = builder.Build();
        app.MapRazorPages();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        CheckLinks(await client.GetStringAsync("/", timeout.Token), "href=\"/feature-flags\"");
        CheckLinks(await client.GetStringAsync("/feature-flags", timeout.Token), "href=\"/\"");
        CheckLinks(await ReadFragment("/?handler=Data"), "#aprovacoes-prd");
        CheckLinks(await ReadFragment("/feature-flags?handler=Data"), "https://dev.azure.com/example/_workitems/edit/");
        CheckLinks(await ReadFragment("/feature-flags?handler=Debt"), "https://dev.azure.com/example/_workitems/edit/");

        async Task<string> ReadFragment(string path)
        {
            while (true)
            {
                using var response = await client.GetAsync(path, timeout.Token);
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    await Task.Delay(20, timeout.Token);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                return json.RootElement.GetProperty("html").GetString()!;
            }
        }
    }

    private static void CheckLinks(string html, string expectedDestination)
    {
        var links = Regex.Matches(html, """<a\b[^>]*\bhref="[^"]+"[^>]*>""");
        Assert.Contains(links, link => link.Value.Contains(expectedDestination, StringComparison.Ordinal));
        Assert.All(links, link =>
        {
            Assert.Contains("target=\"_blank\"", link.Value);
            Assert.Contains("rel=\"noopener noreferrer\"", link.Value);
        });
    }

    private sealed class DemoFlagsWithLinks(DemoFeatureFlagSource demo) : IFeatureFlagSource
    {
        public async Task<FlagReviewItems> LoadReviewItemsAsync(string workItemType, CancellationToken cancellationToken)
        {
            var data = await demo.LoadReviewItemsAsync(workItemType, cancellationToken);
            return data with { Demands = data.Demands.Select(item => item with
            {
                Url = $"https://dev.azure.com/example/_workitems/edit/{item.Id}"
            }).ToArray() };
        }
    }
}
