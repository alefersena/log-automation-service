using LogAutomation.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LogAutomation.Worker;

// Roda o ciclo para todas as corretoras e serviços.
// O paralelismo é controlado por um SemaphoreSlim com o limite do
// config.json (MaximoParalelismo): no máximo N serviços ao mesmo tempo.
// Cada pipeline adquire uma vaga antes de começar e devolve no fim,
// mesmo se der erro — sem isso, uma falha travaria as próximas execuções.
public sealed class BackupOrchestrator
{
    private readonly ILogger<BackupOrchestrator> _logger;
    private readonly IOptionsMonitor<AppConfig> _config;
    private readonly LogProcessor _processor;
    private readonly StatusStore _statusStore;
    private readonly PendingUploadStore _pendingStore;
    private readonly SemaphoreSlim _gate;
    private readonly int _maxParallelism;

    public BackupOrchestrator(
        ILogger<BackupOrchestrator> logger,
        IOptionsMonitor<AppConfig> config,
        LogProcessor processor,
        StatusStore statusStore,
        PendingUploadStore pendingStore)
    {
        _logger = logger;
        _config = config;
        _processor = processor;
        _statusStore = statusStore;
        _pendingStore = pendingStore;

        _maxParallelism = Math.Max(1,
            config.CurrentValue.BackupSettings.GlobalSettings.MaximoParalelismo);
        _gate = new SemaphoreSlim(_maxParallelism, _maxParallelism);
        _statusStore.MaxParallelism = _maxParallelism;
    }

    // Ciclo completo: backup, compactação, envio ao storage e expurgo.
    public async Task RunDailyCycleAsync(
        DateTimeOffset? nextRun,
        string jobName,
        CancellationToken cancellationToken)
    {
        var config = _config.CurrentValue;
        var global = config.BackupSettings.GlobalSettings;

        if (!global.EnableBackup)
        {
            _logger.LogInformation("EnableBackup=false, ciclo ignorado.");
            return;
        }

        var services = config.BackupSettings.Corretoras
            .SelectMany(b => b.Services.Select(s => (Broker: b, Service: s)))
            .ToList();

        _logger.LogInformation(
            "Ciclo diário ({Job}): {Count} serviço(s), no máximo {Max} em paralelo.",
            jobName, services.Count, _maxParallelism);

        var tasks = services.Select(pair =>
            RunOneServiceAsync(pair.Broker, pair.Service, global, nextRun, jobName, cancellationToken));
        await Task.WhenAll(tasks);
    }

    private async Task RunOneServiceAsync(
        BrokerConfig broker,
        ServiceConfig service,
        GlobalSettings global,
        DateTimeOffset? nextRun,
        string jobName,
        CancellationToken cancellationToken)
    {
        var displayName = $"{broker.Name}/{service.Alias}";
        var now = DateTimeOffset.Now;

        // Adquire uma vaga no semáforo. Se o limite já estiver cheio,
        // espera aqui até um serviço terminar e liberar a vaga.
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _logger.LogInformation("Processando {Service}...", displayName);

            // O pipeline é síncrono; roda numa thread do pool para o
            // semáforo valer de verdade: sem o Task.Run, os serviços
            // rodariam um após o outro na mesma thread.
            var result = await Task.Run(
                () => _processor.ProcessAsync(broker, service, global, cancellationToken),
                cancellationToken);

            _statusStore.UpdateService(new ServiceStatus
            {
                Broker = broker.Name,
                Name = service.Alias,
                LastRun = now.ToString("o"),
                NextRun = nextRun?.ToString("o") ?? string.Empty,
                LastJob = jobName,
                Status = result.Skipped ? "Ignorado" : result.Ok ? "OK" : "Erro",
                FilesProcessed = result.FilesProcessed,
                FilesSentToStorage = result.FilesSentToStorage,
                FilesPurged = result.FilesPurged,
                FilesPurgedFromStorage = result.FilesPurgedFromStorage,
                PendingUploads = result.PendingUploads,
                LastError = result.Error,
            });

            if (result.Ok)
            {
                _logger.LogInformation(
                    "{Service}: {Processed} processado(s), {Sent} enviado(s) ao storage, " +
                    "{Purged} expurgado(s) do backup, {PurgedStorage} do storage" +
                    "{Pending}.",
                    displayName, result.FilesProcessed, result.FilesSentToStorage,
                    result.FilesPurged, result.FilesPurgedFromStorage,
                    result.PendingUploads > 0 ? $", {result.PendingUploads} pendente(s) de retry" : "");
            }
            else if (!result.Skipped)
            {
                _logger.LogError("{Service}: {Error}", displayName, result.Error);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // Retry dos pacotes que não foram para o storage.
    public async Task RunRetryCycleAsync(
        DateTimeOffset? nextRun,
        string jobName,
        CancellationToken cancellationToken)
    {
        var config = _config.CurrentValue;
        var global = config.BackupSettings.GlobalSettings;

        _logger.LogInformation("Retry ({Job}): verificando pacotes pendentes...", jobName);

        var retried = await _processor.RetryPendingUploadsAsync(config, cancellationToken);
        var pendingCount = _pendingStore.Load().Count;
        var now = DateTimeOffset.Now;

        foreach (var (broker, alias, count) in retried)
        {
            var report = _statusStore.Load();
            var existing = report.Services.FirstOrDefault(s =>
                s.Broker == broker && s.Name == alias);

            _statusStore.UpdateService(new ServiceStatus
            {
                Broker = broker,
                Name = alias,
                LastRun = existing?.LastRun ?? now.ToString("o"),
                NextRun = nextRun?.ToString("o") ?? existing?.NextRun ?? string.Empty,
                LastJob = jobName,
                Status = existing?.Status ?? "OK",
                FilesProcessed = existing?.FilesProcessed ?? 0,
                FilesSentToStorage = (existing?.FilesSentToStorage ?? 0) + count,
                FilesPurged = existing?.FilesPurged ?? 0,
                FilesPurgedFromStorage = existing?.FilesPurgedFromStorage ?? 0,
                RetriedUploads = (existing?.RetriedUploads ?? 0) + count,
                PendingUploads = pendingCount,
                LastError = existing?.LastError ?? string.Empty,
            });
        }

        _logger.LogInformation(
            "Retry ({Job}): {Count} envio(s) recuperado(s), {Pending} pendente(s).",
            jobName, retried.Sum(r => r.Retried), pendingCount);
    }
}
