using System.Globalization;
using Dashboard.Metrics;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("pt-BR");

builder.Services.AddRazorPages();
builder.Services.AddOptions<AzureDevOpsOptions>()
    .BindConfiguration("AzureDevOps")
    .Validate(o => o.DemoMode || (!string.IsNullOrWhiteSpace(o.Organization)
        && !string.IsNullOrWhiteSpace(o.Project) && !string.IsNullOrWhiteSpace(o.Pat)
        && o.ProductionEnvironments.Any(n => !string.IsNullOrWhiteSpace(n))),
        "Configure Organização, Projeto, PAT e pelo menos um ambiente de produção ou use o modo demonstração.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<AzureDevOpsClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<DemoMetricsSource>();
builder.Services.AddScoped<IMetricsSource>(services => services.GetRequiredService<IOptions<AzureDevOpsOptions>>().Value.DemoMode
    ? services.GetRequiredService<DemoMetricsSource>()
    : services.GetRequiredService<AzureDevOpsClient>());

var app = builder.Build();
app.UseStaticFiles();
app.MapRazorPages();
app.Run();
