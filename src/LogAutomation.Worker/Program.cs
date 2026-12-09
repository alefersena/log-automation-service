using LogAutomation.Core;
using LogAutomation.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Quartz;

var builder = Host.CreateDefaultBuilder(args);

// Localiza o config.json (pasta atual, subindo, ou pasta do exe) e faz
// os caminhos relativos dele apontarem para a pasta onde ele está.
var configPath = ConfigLocator.UseConfigDirectory(ConfigLocator.FindConfigFile());

// Como Windows Service, o diretório de trabalho é System32. O
// UseWindowsService ajusta a raiz do conteúdo para a pasta do exe,
// onde o config.json é publicado junto. Como console, a raiz é o
// diretório atual (a raiz do repositório com dotnet run).
if (OperatingSystem.IsWindows())
{
    builder.UseWindowsService(options =>
    {
        options.ServiceName = "LogAutomationService";
    });
}

// O config.json fica na saída do build (link para o arquivo da raiz).
// reloadOnChange: true permite editar o JSON com o Worker rodando.
builder.ConfigureAppConfiguration(config =>
{
    config.AddJsonFile(configPath, optional: false, reloadOnChange: true);
});

builder.ConfigureServices((context, services) =>
{
    services.Configure<AppConfig>(context.Configuration);
    services.AddSingleton<CompressorFactory>();
    services.AddSingleton<IServiceController, SimulatedServiceController>();
    services.AddSingleton(sp =>
    {
        var config = sp.GetRequiredService<IOptionsMonitor<AppConfig>>().CurrentValue;
        return new PendingUploadStore(config.BackupSettings.GlobalSettings.PendingFilePath);
    });
    services.AddSingleton<LogProcessor>();
    services.AddSingleton(sp =>
    {
        var config = sp.GetRequiredService<IOptionsMonitor<AppConfig>>().CurrentValue;
        return new StatusStore(config.BackupSettings.GlobalSettings.StatusFilePath);
    });
    services.AddSingleton<BackupOrchestrator>();
    services.AddSingleton<JobCompletionTracker>();

    // Agendamento com Quartz, a partir da seção Quartz do config.json.
    // O JobName do config decide qual classe executa; um nome desconhecido
    // é ignorado com aviso no log.
    services.AddQuartz(q =>
    {
        var config = context.Configuration.Get<AppConfig>() ?? new AppConfig();
        foreach (var job in config.Quartz.Jobs.Where(j => j.Enabled))
        {
            var jobType = job.JobName switch
            {
                "RotinaDiariaBackupLogs" => typeof(DailyBackupJob),
                "RetryStoragePendentes" => typeof(RetryStorageJob),
                _ => null,
            };

            if (jobType is null)
            {
                Console.WriteLine($"Aviso: job desconhecido no config.json, ignorado: {job.JobName}");
                continue;
            }

            var key = new JobKey(job.JobName, job.JobGroup);
            q.AddJob(jobType, key, j => j.WithDescription(job.Description));
            q.AddTrigger(t => t
                .ForJob(key)
                .WithIdentity(job.TriggerName, job.JobGroup)
                .WithCronSchedule(job.CronExpression)
                .WithDescription(job.Description));
        }
    });
    services.AddQuartzHostedService(q => q.WaitForJobsToComplete = true);

    // Disparo manual, para testar sem esperar o cron.
    //   dotnet run --project src/LogAutomation.Worker -- --run-once
    //   dotnet run --project src/LogAutomation.Worker -- --run-retry
    var manualJobs = new List<string>();
    if (args.Contains("--run-once")) manualJobs.Add("RotinaDiariaBackupLogs");
    if (args.Contains("--run-retry")) manualJobs.Add("RetryStoragePendentes");

    if (manualJobs.Count > 0)
    {
        services.AddHostedService(sp =>
            ActivatorUtilities.CreateInstance<ManualRunService>(sp, manualJobs));
    }
});

var host = builder.Build();
host.Run();
