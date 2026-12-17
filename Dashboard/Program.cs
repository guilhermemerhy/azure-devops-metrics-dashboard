using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Dashboard.FeatureFlags;
using Dashboard.Metrics;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var azureDevOpsPat = Environment.GetEnvironmentVariable("AZURE_DEVOPS_PAT");

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("pt-BR");

builder.Services.AddRazorPages();
builder.Services.AddMemoryCache();
builder.Services.AddOptions<PullRequestFlowOptions>()
    .BindConfiguration("PullRequestFlow")
    .Validate(o => o.StaleDays >= 0, "Configure um limite de idade de PR não negativo.")
    .ValidateOnStart();
builder.Services.AddOptions<PullRequestGoalOptions>()
    .BindConfiguration("PullRequestGoals")
    .Validate(o => o.SizeLines > 0 && double.IsFinite(o.ReviewHours) && o.ReviewHours > 0
        && double.IsFinite(o.LifecycleHours) && o.LifecycleHours > 0
        && double.IsFinite(o.PickupHours) && o.PickupHours > 0, "Configure metas de PR positivas.")
    .ValidateOnStart();
builder.Services.AddOptions<AzureDevOpsOptions>()
    .BindConfiguration("AzureDevOps")
    .PostConfigure(options => options.AddRepositoryExclusions(builder.Configuration["AZURE_DEVOPS_EXCLUDED_REPOSITORIES"]))
    .Validate(o => o.MaxConcurrency is >= 1 and <= 32 && o.CacheMinutes is >= 0 and <= 60,
        "Configure AzureDevOps:MaxConcurrency entre 1 e 32 e AzureDevOps:CacheMinutes entre 0 e 60.")
    .Validate(o => o.RefreshMinutes is >= 1 and <= 60, "Configure AzureDevOps:RefreshMinutes entre 1 e 60.")
    .Validate(o => o.PendingPostDeployWarningHours > 0, "Configure AzureDevOps:PendingPostDeployWarningHours com um número positivo de horas.")
    .Validate(o => o.DemoMode || (!string.IsNullOrWhiteSpace(o.Organization)
        && !string.IsNullOrWhiteSpace(o.Project) && !string.IsNullOrWhiteSpace(azureDevOpsPat)
        && o.ProductionEnvironments.Any(n => !string.IsNullOrWhiteSpace(n))),
        "Configure Organização, Projeto, AZURE_DEVOPS_PAT e pelo menos um ambiente de produção ou use o modo demonstração.")
    .ValidateOnStart();
builder.Services.AddOptions<FeatureFlagsOptions>()
    .BindConfiguration("FeatureFlags")
    .Validate(o => !string.IsNullOrWhiteSpace(o.WorkItemType) && o.DaysThreshold is >= 0 and <= 36500
        && o.ClosedStates.Any(state => !string.IsNullOrWhiteSpace(state)), "Configure os critérios de Feature Flags.")
    .ValidateOnStart();
builder.Services.AddOptions<TechnologyOptions>().BindConfiguration("Technology")
    .Validate(o => o.RefreshHours is >= 1 and <= 168 && o.LookbackDays is >= 1 and <= 365
        && o.MinimumCompletedPullRequests >= 1 && o.TrunkTargetPercent is >= 1 and <= 100
        && o.GitFlowTargetPercent is >= 1 and <= 100 && o.TrunkMedianHours >= 1
        && o.MaxProjectsPerRepository is >= 1 and <= 100 && o.MaxOtherManifestsPerRepository is >= 1 and <= 100
        && o.MaxManifestBytes is >= 1024 and <= 16 * 1024 * 1024, "Configure limites válidos em Technology.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<BackgroundMetrics>();
builder.Services.AddHostedService(services => services.GetRequiredService<BackgroundMetrics>());
builder.Services.AddSingleton<AzureDevOpsRequestLimiter>();
builder.Services.AddTransient<AzureDevOpsConcurrencyHandler>();
builder.Services.AddHttpClient<AzureDevOpsClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    if (!string.IsNullOrWhiteSpace(azureDevOpsPat))
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($":{azureDevOpsPat}")));
}).AddHttpMessageHandler<AzureDevOpsConcurrencyHandler>();
builder.Services.AddSingleton<DemoMetricsSource>();
builder.Services.AddSingleton<DemoFeatureFlagSource>();
builder.Services.AddScoped<IMetricsSource>(services => services.GetRequiredService<IOptions<AzureDevOpsOptions>>().Value.DemoMode
    ? services.GetRequiredService<DemoMetricsSource>()
    : services.GetRequiredService<AzureDevOpsClient>());
builder.Services.AddScoped<IFeatureFlagSource>(services => services.GetRequiredService<IOptions<AzureDevOpsOptions>>().Value.DemoMode
    ? services.GetRequiredService<DemoFeatureFlagSource>()
    : services.GetRequiredService<AzureDevOpsClient>());

var app = builder.Build();
app.UseStaticFiles();
app.MapRazorPages();
app.Run();
