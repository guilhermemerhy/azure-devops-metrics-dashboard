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
    public async Task PagesAndSnapshotFragmentsOpenOnlyExternalLinksInNewTabs()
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

        var dashboard = await client.GetStringAsync("/", timeout.Token);
        var flags = await client.GetStringAsync("/feature-flags", timeout.Token);
        var catalog = await client.GetStringAsync("/tecnologia", timeout.Token);
        CheckLinks(dashboard, client.BaseAddress, "href=\"/feature-flags\"");
        CheckLinks(flags, client.BaseAddress, "href=\"/\"");
        CheckLinks(catalog, client.BaseAddress, "href=\"/tecnologia\"");
        Assert.Contains("Stack tecnológico", WebUtility.HtmlDecode(catalog));
        CheckFilterPreferences(dashboard, "dashboard", "/");
        CheckFilterPreferences(flags, "flags", "/feature-flags");
        CheckFilterPreferences(catalog, "technology", "/tecnologia");
        CheckLinks(await ReadFragment("/?handler=Data"), client.BaseAddress, "href=\"#aprovacoes-prd\"");
        CheckLinks(await ReadFragment("/feature-flags?handler=Data"), client.BaseAddress, "https://dev.azure.com/example/_workitems/edit/");
        CheckLinks(await ReadFragment("/feature-flags?handler=Debt"), client.BaseAddress, "https://dev.azure.com/example/_workitems/edit/");
        var technology = await ReadFragment("/tecnologia?handler=Data&Repositorio=commerce&Repositorio=removed");
        Assert.Contains("net10.0", technology);
        Assert.Contains("21.2.4", technology);
        Assert.DoesNotContain("net8.0", technology);
        Assert.Contains("Cloud (Kubernetes)", technology);
        Assert.Contains("/k8s/deployment.yaml", technology);
        Assert.Contains("data-sort=\"pipeline\"", technology);
        Assert.Contains("data-sort=\"hospedagem\"", technology);
        Assert.Contains("net8.0", await ReadFragment("/tecnologia?handler=Data&Repositorio=removed"));
        var staleFilters = await ReadFragment("/?handler=Data&Repositorio=removed");
        Assert.Contains("Repositórios selecionados que não estão mais disponíveis foram ignorados.", WebUtility.HtmlDecode(staleFilters));
        Assert.Contains("href=\"#aprovacoes-prd\"", staleFilters);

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

    private static void CheckFilterPreferences(string html, string page, string path)
    {
        Assert.Matches($"""<head>[\s\S]*<script\b[^>]*src="/js/filter-preferences\.js[^"]*"[^>]*data-page="{page}"[^>]*>""", html);
        Assert.Matches($"""<a\b(?=[^>]*data-clear-filters)(?=[^>]*href="{Regex.Escape(path)}")[^>]*>Limpar filtros</a>""", html);
    }

    private static void CheckLinks(string html, Uri origin, string expectedDestination)
    {
        var links = Regex.Matches(html, """<a\b[^>]*\bhref="([^"]+)"[^>]*>""");
        Assert.Contains(links, link => link.Value.Contains(expectedDestination, StringComparison.Ordinal));
        Assert.All(links, link =>
        {
            var href = WebUtility.HtmlDecode(link.Groups[1].Value);
            if (Uri.TryCreate(origin, href, out var destination)
                && destination.Scheme is "http" or "https"
                && destination.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
            {
                Assert.Contains("target=\"_blank\"", link.Value);
                Assert.Contains("rel=\"noopener noreferrer\"", link.Value);
            }
            else
                Assert.DoesNotContain("target=\"_blank\"", link.Value);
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
