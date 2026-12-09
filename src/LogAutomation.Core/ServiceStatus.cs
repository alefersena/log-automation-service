using System.Text.Json;

namespace LogAutomation.Core;

// Status de um serviço depois de uma execução do pipeline.
public sealed class ServiceStatus
{
    public string Broker { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string LastRun { get; set; } = string.Empty;
    public string NextRun { get; set; } = string.Empty;
    public string LastJob { get; set; } = string.Empty;
    public string Status { get; set; } = "Nunca executado";
    public int FilesProcessed { get; set; }
    public int FilesSentToStorage { get; set; }
    public int FilesPurged { get; set; }
    public int FilesPurgedFromStorage { get; set; }
    public int RetriedUploads { get; set; }
    public int PendingUploads { get; set; }
    public string LastError { get; set; } = string.Empty;
}

public sealed class StatusReport
{
    public string GeneratedAt { get; set; } = string.Empty;

    // Limite de paralelismo em vigor (SemaphoreSlim do orquestrador).
    public int MaxParallelism { get; set; }
    public List<ServiceStatus> Services { get; set; } = new();
}

// Lê e grava o arquivo de status que o Worker produz e o Dashboard consome.
// O lock existe porque o Worker pode processar serviços em paralelo
// enquanto o Dashboard lê o arquivo no mesmo instante.
public sealed class StatusStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;

    // Definido pelo orquestrador a cada ciclo, a partir do config.json.
    public int MaxParallelism { get; set; } = 4;

    public StatusStore(string path)
    {
        _path = path;
    }

    public StatusReport Load()
    {
        lock (Gate)
        {
            return LoadLocked();
        }
    }

    private StatusReport LoadLocked()
    {
        if (!File.Exists(_path))
            return new StatusReport { GeneratedAt = DateTimeOffset.Now.ToString("o"), MaxParallelism = MaxParallelism };

        try
        {
            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<StatusReport>(json)
                ?? new StatusReport { GeneratedAt = DateTimeOffset.Now.ToString("o"), MaxParallelism = MaxParallelism };
        }
        catch
        {
            // Arquivo corrompido ou sendo escrito: devolve relatório vazio
            // em vez de quebrar o Dashboard.
            return new StatusReport { GeneratedAt = DateTimeOffset.Now.ToString("o"), MaxParallelism = MaxParallelism };
        }
    }

    public void Save(StatusReport report)
    {
        lock (Gate)
        {
            SaveLocked(report);
        }
    }

    private void SaveLocked(StatusReport report)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        // Escreve num arquivo temporário e troca no final para o Dashboard
        // nunca ler um JSON pela metade.
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(report, JsonOptions));
        File.Move(temp, _path, overwrite: true);
    }

    public void UpdateService(ServiceStatus status)
    {
        // Um único lock para ler, alterar e gravar: sem ele, dois serviços
        // processados em paralelo liam o mesmo relatório e o último a
        // gravar apagava a entrada do outro.
        lock (Gate)
        {
            var report = LoadLocked();
            var existing = report.Services.FirstOrDefault(s =>
                s.Broker == status.Broker && s.Name == status.Name);

            if (existing is null)
                report.Services.Add(status);
            else
                report.Services[report.Services.IndexOf(existing)] = status;

            report.GeneratedAt = DateTimeOffset.Now.ToString("o");
            report.MaxParallelism = MaxParallelism;
            SaveLocked(report);
        }
    }
}
