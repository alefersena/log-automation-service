using LogAutomation.Core;
using LogAutomation.Dashboard.Blazor.Components;

var configPath = ConfigLocator.UseConfigDirectory(ConfigLocator.FindConfigFile());

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5001");
builder.Configuration.AddJsonFile(configPath, optional: false, reloadOnChange: true);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Configuração e status são lidos das mesmas fontes do Dashboard
// em API mínima: config.json e o status.json que o Worker escreve.
builder.Services.AddSingleton(_ =>
    builder.Configuration.Get<AppConfig>() ?? new AppConfig());
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<AppConfig>();
    return new StatusStore(config.BackupSettings.GlobalSettings.StatusFilePath);
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
