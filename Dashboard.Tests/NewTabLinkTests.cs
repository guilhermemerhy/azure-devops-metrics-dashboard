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
        builder.Services.Configure<FeatureFlagsOptions>(options => options.ClosedStates = ["Closed"]);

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
        Assert.Contains("name=\"demanda\"", flags);
        Assert.Contains("id=\"flag-demand-clear\"", flags);
        CheckFilterPreferences(catalog, "technology", "/tecnologia");
        var dashboardFragment = await ReadFragment("/?handler=Data");
        CheckLinks(dashboardFragment, client.BaseAddress, "href=\"#aprovacoes-prd\"");
        var doraLevels = WebUtility.HtmlDecode(Regex.Match(dashboardFragment, """<details id="dora-levels"[^>]*>[\s\S]*?</details>""").Value);
        Assert.Contains("O que significam os níveis DORA?", doraLevels);
        Assert.Contains("<td>≥ 1 a cada 7 dias e < 1/dia</td>", doraLevels);
        Assert.Contains("<td>< 30 dias e ≥ 7 dias</td>", doraLevels);
        Assert.Contains("<td>≤ 5%</td>", doraLevels);
        Assert.Contains("<td>> 15%</td>", doraLevels);
        Assert.Contains("<td>< 24 h e ≥ 1 h</td>", doraLevels);
        var flagFragment = await ReadFragment("/feature-flags?handler=Data");
        CheckLinks(flagFragment, client.BaseAddress, "https://dev.azure.com/example/_workitems/edit/");
        var relatedRow = Regex.Match(flagFragment, """data-sort-value="516"(?:(?!</tr>)[\s\S])*""").Value;
        Assert.Equal(2, Regex.Matches(relatedRow, ">Relacionado<").Count);
        Assert.Contains("https://dev.azure.com/example/_workitems/edit/466", relatedRow);
        Assert.Contains("https://dev.azure.com/example/_workitems/edit/501", relatedRow);
        Assert.DoesNotContain("data-sort-value=\"516\"", flagFragment.Split("id=\"sem-pai\"")[1]);
        CheckLinks(await ReadFragment("/feature-flags?handler=Debt"), client.BaseAddress, "https://dev.azure.com/example/_workitems/edit/");
        var searchedDebt = await ReadFragment("/feature-flags?handler=Debt&demanda=OPERACOES&board=operations&responsavel=Bruno");
        Assert.Contains("data-demand-name=\"OPERACOES\"", searchedDebt);
        Assert.Contains("#516", searchedDebt);
        Assert.DoesNotContain("#630", searchedDebt);
        var technology = await ReadFragment("/tecnologia?handler=Data&Repositorio=commerce&Repositorio=removed");
        Assert.Contains("aria-label=\"net10.0\"", technology);
        Assert.Contains("21.2.4", technology);
        Assert.DoesNotContain("aria-label=\"net8.0\"", technology);
        Assert.Contains("Cloud (Kubernetes)", technology);
        Assert.Contains("/Dockerfile + pasta /k8s", WebUtility.HtmlDecode(technology));
        Assert.Contains("value=\"1\" aria-label=\"YAML\"", technology);
        Assert.Contains("value=\"1\" aria-label=\"Cloud (Kubernetes)\"", technology);
        Assert.Contains("value=\"0\" aria-label=\"On-premise\"", technology);
        Assert.Contains("data-sort=\"pipeline\"", technology);
        Assert.Contains("data-sort=\"hospedagem\"", technology);
        Assert.Contains("data-sort=\"tecnologias\"", technology);
        Assert.Contains("nuget:OpenTelemetry.Extensions.Hosting", technology);
        Assert.DoesNotContain("aria-label=\"Indefinido\"", technology);
        var filteredTechnology = await ReadFragment("/tecnologia?handler=Data&Tecnologia=MassTransit&Tecnologia=Tecnologia-removida");
        Assert.Contains("net10.0", filteredTechnology);
        Assert.Contains("aria-label=\"net8.0\"", filteredTechnology);
        Assert.DoesNotContain("netstandard2.0", filteredTechnology);
        var emptyTechnology = await ReadFragment("/tecnologia?handler=Data&Repositorio=commerce&Tecnologia=Azure%20App%20Configuration");
        Assert.DoesNotContain("data-sort=\"tecnologias\"", emptyTechnology);
        Assert.Contains("Nenhum repositório monitorado corresponde ao filtro.", WebUtility.HtmlDecode(emptyTechnology));
        var fullTechnology = await ReadFragment("/tecnologia?handler=Data&Repositorio=removed");
        var configTechnology = WebUtility.HtmlDecode(await ReadFragment("/tecnologia?handler=Data&Repositorio=data-pipelines&Tecnologia=OpenTelemetry"));
        Assert.Contains("configuração OpenTelemetry · /src/Data.Pipelines/appsettings.Production.json", configTechnology);
        Assert.DoesNotContain("OpenTelemetry · sem versão", configTechnology);
        Assert.Contains("aria-label=\"net8.0\"", fullTechnology);
        Assert.DoesNotContain("technology-cards", fullTechnology);
        var chartHeadings = Regex.Matches(fullTechnology, """<div class="chart-heading">\s*<h2>(.*?)</h2>""", RegexOptions.Singleline);
        Assert.Equal(["Modelos de branch", "Tipos de pipeline", "Hospedagem", "Versões .NET", "Versões do Angular"],
            chartHeadings.Select(match => WebUtility.HtmlDecode(match.Groups[1].Value.Split('<')[0].Trim())));
        var chartHelp = new[] { "release/*", "artefato de build", "HelmDeploy" };
        for (var i = 0; i < chartHelp.Length; i++)
        {
            var heading = chartHeadings[i].Value;
            var tooltipId = Regex.Match(heading, "aria-describedby=\"([^\"]+)\"").Groups[1].Value;
            Assert.NotEmpty(tooltipId);
            Assert.Contains($"id=\"{tooltipId}\" class=\"metric-tooltip\" role=\"tooltip\"", heading);
            Assert.Contains(chartHelp[i], WebUtility.HtmlDecode(heading));
        }
        Assert.Equal(["GitFlow", "Trunk-based", "Indefinido"],
            Regex.Matches(fullTechnology, """<meter[^>]+aria-label="(GitFlow|Trunk-based|Indefinido)"[^>]*>""")
                .Select(match => match.Groups[1].Value));
        const string facetFilters = "ModeloBranch=GitFlow&TipoPipeline=YAML%20%2B%20Cl%C3%A1ssico&Hospedagem=Cloud%20(Kubernetes)&VersaoDotNet=net8.0&VersaoAngular=18.2.13%20(%5E18.0.0)";
        var facetTechnology = WebUtility.HtmlDecode(await ReadFragment($"/tecnologia?handler=Data&{facetFilters}&Repositorio=catalogo&Repositorio=portal"));
        Assert.Equal(5, Regex.Matches(facetTechnology, """aria-current="true" aria-label="Remover filtro""").Count);
        Assert.Equal(["catalogo"], TechRows(facetTechnology));
        Assert.Contains("""name="VersaoDotNet" value="net8.0""", facetTechnology);
        Assert.Contains("""name="VersaoAngular" value="18.2.13 (^18.0.0)""", facetTechnology);
        var removalUrl = Regex.Match(facetTechnology, """href="([^"]+)" data-preserve-sort aria-label="Remover filtro Modelos de branch: GitFlow""").Groups[1].Value;
        Assert.StartsWith("/tecnologia?", removalUrl);
        Assert.DoesNotContain("ModeloBranch=", removalUrl);
        Assert.Contains("Repositorio=catalogo&Repositorio=portal", removalUrl);
        Assert.Contains("VersaoDotNet=net8.0", removalUrl);
        var branchFacet = await ReadFragment("/tecnologia?handler=Data&ModeloBranch=GitFlow&VersaoDotNet=obsolete");
        Assert.Equal(["catalogo", "data-pipelines", "portal"], TechRows(branchFacet));
        Assert.DoesNotContain("""aria-label="net10.0""", branchFacet);
        var conflictingFacets = await ReadFragment("/tecnologia?handler=Data&ModeloBranch=GitFlow&VersaoDotNet=net10.0");
        Assert.Empty(TechRows(conflictingFacets));
        Assert.Contains("""class="technology-filter-chips""", conflictingFacets);
        var allSelectedRepos = await ReadFragment("/tecnologia?handler=Data&Repositorio=commerce&Repositorio=catalogo&Repositorio=portal&Repositorio=infra-platform&Repositorio=shared-libs&Repositorio=data-pipelines");
        Assert.Equal(6, TechRows(allSelectedRepos).Count());
        Assert.Contains("Stack por repositório (6)", WebUtility.HtmlDecode(allSelectedRepos));
        Assert.Contains("Todos os repositórios", WebUtility.HtmlDecode(allSelectedRepos));
        Assert.DoesNotContain("Repositorio=commerce", allSelectedRepos);

        var postTechnology = await PostFragment("/tecnologia?handler=Data", ["commerce", "catalogo"]);
        Assert.Equal(["catalogo", "commerce"], TechRows(postTechnology));
        Assert.Contains("Stack por repositório (2 de 6)", WebUtility.HtmlDecode(postTechnology));
        Assert.Contains("2 repositórios selecionados", WebUtility.HtmlDecode(postTechnology));
        Assert.DoesNotContain("Repositorio=commerce", postTechnology);

        var postDashboard = await PostFragment("/?handler=Data&Inicio=2025-01-01&Fim=2025-12-31&Agrupamento=mes&Camada=Backend", ["commerce", "catalogo"]);
        Assert.Contains("2 repositórios selecionados", WebUtility.HtmlDecode(postDashboard));
        Assert.DoesNotContain("Repositorio=commerce", DeliveryList(postDashboard, "deployment-list-title"));

        static IEnumerable<string> TechRows(string html) =>
            Regex.Matches(html, """<th scope="row" data-sort-value="([^"]+)">""").Select(match => match.Groups[1].Value);

        var staleFilters = await ReadFragment("/?handler=Data&Repositorio=removed");
        Assert.Contains("Repositórios selecionados que não estão mais disponíveis foram ignorados.", WebUtility.HtmlDecode(staleFilters));
        Assert.Contains("href=\"#aprovacoes-prd\"", staleFilters);

        const string deliveryFilters = "Inicio=2025-01-01&Fim=2025-12-31&Agrupamento=mes&Camada=Backend&Repositorio=commerce&Repositorio=catalogo";
        var deliveries = await ReadFragment($"/?handler=Data&{deliveryFilters}");
        var firstDeploys = DeliveryList(deliveries, "deployment-list-title");
        var firstPrs = DeliveryList(deliveries, "completed-list-title");
        Assert.Contains("1–20 de ", firstDeploys);
        Assert.Contains("1–20 de ", firstPrs);
        Assert.Equal(20, Regex.Matches(firstDeploys, "<tr>").Count - 1);
        Assert.Equal(20, Regex.Matches(firstPrs, "<tr>").Count - 1);
        var nextDeployPage = Regex.Match(firstDeploys, """<a href="([^"]+)" rel="next">""").Groups[1].Value;
        var nextUrl = new Uri(client.BaseAddress, nextDeployPage);
        Assert.EndsWith("#deployment-list-title", nextUrl.Fragment);
        Assert.Contains("Repositorio=commerce&Repositorio=catalogo", nextUrl.Query);
        Assert.Contains("PaginaPrs=1", nextUrl.Query);
        Assert.Contains("PaginaDeploys=2", nextUrl.Query);
        Assert.DoesNotContain("handler=", nextUrl.Query, StringComparison.OrdinalIgnoreCase);

        var later = await ReadFragment($"/?handler=Data&{deliveryFilters}&PaginaDeploys=4&PaginaPrs=2&TamanhoPrs=50");
        var laterDeploys = DeliveryList(later, "deployment-list-title");
        var laterPrs = DeliveryList(later, "completed-list-title");
        Assert.Contains("61–80 de ", laterDeploys);
        Assert.Contains("51–100 de ", laterPrs);
        Assert.Equal(20, Regex.Matches(laterDeploys, "<tr>").Count - 1);
        Assert.Equal(50, Regex.Matches(laterPrs, "<tr>").Count - 1);
        Assert.DoesNotContain(Regex.Match(firstPrs, "datetime=\"[^\"]+\"").Value, laterPrs);
        var clamped = await ReadFragment($"/?handler=Data&{deliveryFilters}&PaginaDeploys=2147483647&PaginaPrs=-1&TamanhoPrs=999");
        Assert.DoesNotContain("rel=\"next\"", DeliveryList(clamped, "deployment-list-title"));
        Assert.Contains("1–20 de ", DeliveryList(clamped, "completed-list-title"));

        static string DeliveryList(string html, string id) =>
            WebUtility.HtmlDecode(Regex.Match(html, $@"id=""{id}""[\s\S]*?</article>").Value);

        async Task<string> PostFragment(string path, string[] repositories)
        {
            var body = JsonSerializer.Serialize(new { repositories });
            while (true)
            {
                using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(path, content, timeout.Token);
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
            return data with { Demands = WithLinks(data.Demands), LinkedItems = WithLinks(data.LinkedItems) };

            static FlagWorkItem[] WithLinks(IEnumerable<FlagWorkItem> items) => items.Select(item => item with
            {
                Url = $"https://dev.azure.com/example/_workitems/edit/{item.Id}"
            }).ToArray();
        }
    }
}
