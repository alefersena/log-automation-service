using System.Collections.Concurrent;
using LogAutomation.Core;
using Microsoft.Extensions.Options;
using Quartz;

namespace LogAutomation.Worker;

// DisallowConcurrentExecution: o job diário nunca roda duas vezes
// ao mesmo tempo, mesmo se um disparo manual cair no horário do cron.
[DisallowConcurrentExecution]
public sealed class DailyBackupJob : IJob
{
    private readonly BackupOrchestrator _orchestrator;
    private readonly IOptions<AppConfig> _config;

    public DailyBackupJob(BackupOrchestrator orchestrator, IOptions<AppConfig> config)
    {
        _orchestrator = orchestrator;
        _config = config;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var nextRun = NextFireTime(context.JobDetail.Key.Name);
        await _orchestrator.RunDailyCycleAsync(
            nextRun, context.JobDetail.Key.Name, context.CancellationToken);
    }

    private DateTimeOffset? NextFireTime(string jobName)
    {
        var cron = _config.Value.Quartz.Jobs
            .FirstOrDefault(j => j.JobName == jobName)?.CronExpression;

        if (string.IsNullOrWhiteSpace(cron))
            return null;

        var expression = new CronExpression(cron);
        return expression.GetNextValidTimeAfter(DateTimeOffset.UtcNow);
    }
}

[DisallowConcurrentExecution]
public sealed class RetryStorageJob : IJob
{
    private readonly BackupOrchestrator _orchestrator;
    private readonly IOptions<AppConfig> _config;

    public RetryStorageJob(BackupOrchestrator orchestrator, IOptions<AppConfig> config)
    {
        _orchestrator = orchestrator;
        _config = config;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var nextRun = NextFireTime(context.JobDetail.Key.Name);
        await _orchestrator.RunRetryCycleAsync(
            nextRun, context.JobDetail.Key.Name, context.CancellationToken);
    }

    private DateTimeOffset? NextFireTime(string jobName)
    {
        var cron = _config.Value.Quartz.Jobs
            .FirstOrDefault(j => j.JobName == jobName)?.CronExpression;

        if (string.IsNullOrWhiteSpace(cron))
            return null;

        var expression = new CronExpression(cron);
        return expression.GetNextValidTimeAfter(DateTimeOffset.UtcNow);
    }
}

// Acompanha o fim de um job disparado manualmente (--run-once / --run-retry)
// para o Worker saber quando pode encerrar.
public sealed class JobCompletionTracker
{
    private readonly ConcurrentDictionary<JobKey, TaskCompletionSource<bool>> _waiting = new();

    public Task<bool> WaitAsync(JobKey key, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var tcs = _waiting.GetOrAdd(key,
            _ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        return tcs.Task.WaitAsync(timeout, cancellationToken);
    }

    public void Complete(JobKey key, bool ok)
    {
        if (_waiting.TryRemove(key, out var tcs))
            tcs.TrySetResult(ok);
    }
}

public sealed class TrackingJobListener : IJobListener
{
    private readonly JobCompletionTracker _tracker;

    public TrackingJobListener(JobCompletionTracker tracker)
    {
        _tracker = tracker;
    }

    public string Name => "TrackingJobListener";

    public Task JobToBeExecuted(IJobExecutionContext context, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task JobExecutionVetoed(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        _tracker.Complete(context.JobDetail.Key, false);
        return Task.CompletedTask;
    }

    public Task JobWasExecuted(
        IJobExecutionContext context,
        JobExecutionException? jobException,
        CancellationToken cancellationToken)
    {
        _tracker.Complete(context.JobDetail.Key, jobException is null);
        return Task.CompletedTask;
    }
}
