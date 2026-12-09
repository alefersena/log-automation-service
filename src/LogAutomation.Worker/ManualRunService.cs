using LogAutomation.Core;
using Microsoft.Extensions.Options;
using Quartz;

namespace LogAutomation.Worker;

// Disparo manual de um job, para testar sem esperar o cron:
//   --run-once  dispara o ciclo diário
//   --run-retry dispara o retry dos pacotes pendentes
// Depois que o job termina, o Worker encerra sozinho.
public sealed class ManualRunService : BackgroundService
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly JobCompletionTracker _tracker;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<ManualRunService> _logger;
    private readonly IOptions<AppConfig> _config;
    private readonly List<string> _jobNames;

    public ManualRunService(
        ISchedulerFactory schedulerFactory,
        JobCompletionTracker tracker,
        IHostApplicationLifetime lifetime,
        ILogger<ManualRunService> logger,
        IOptions<AppConfig> config,
        List<string> jobNames)
    {
        _schedulerFactory = schedulerFactory;
        _tracker = tracker;
        _lifetime = lifetime;
        _logger = logger;
        _config = config;
        _jobNames = jobNames;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var scheduler = await _schedulerFactory.GetScheduler(stoppingToken);

        for (var i = 0; i < 60 && !scheduler.IsStarted; i++)
            await Task.Delay(500, stoppingToken);

        scheduler.ListenerManager.AddJobListener(new TrackingJobListener(_tracker));

        foreach (var jobName in _jobNames)
        {
            var jobConfig = _config.Value.Quartz.Jobs.FirstOrDefault(j => j.JobName == jobName);
            if (jobConfig is null)
            {
                _logger.LogWarning("Job {Job} não existe no config.json, ignorado.", jobName);
                continue;
            }

            var key = new JobKey(jobConfig.JobName, jobConfig.JobGroup);
            _logger.LogInformation("Disparo manual do job {Job}...", jobName);

            await scheduler.TriggerJob(key, stoppingToken);

            try
            {
                var ok = await _tracker.WaitAsync(key, TimeSpan.FromMinutes(5), stoppingToken);
                _logger.LogInformation("Job {Job} terminou (sucesso: {Ok}).", jobName, ok);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Job {Job} não terminou em 5 minutos.", jobName);
            }
        }

        _lifetime.StopApplication();
    }
}
