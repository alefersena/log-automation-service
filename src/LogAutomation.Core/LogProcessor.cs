using Microsoft.Extensions.Logging;

namespace LogAutomation.Core;

public sealed class ProcessResult
{
    public bool Ok { get; set; }
    public bool Skipped { get; set; }
    public int FilesProcessed { get; set; }
    public int FilesSentToStorage { get; set; }
    public int FilesPurged { get; set; }
    public int FilesPurgedFromStorage { get; set; }
    public int RetriedUploads { get; set; }
    public int PendingUploads { get; set; }
    public bool UsedSevenZip { get; set; }
    public string Error { get; set; } = string.Empty;
    public string Warning { get; set; } = string.Empty;
}

// O pipeline, na ordem:
// 1. para o serviço (se ControlaServico), reinicia no fim (se RestartAfterBackup)
// 2. copia os .log da pasta do serviço para a pasta de backup
// 3. compacta num pacote .7z (ou .zip, se o 7-Zip não existir)
// 4. envia para o storage com arquivo .sha256; se falhar, registra
//    o pacote como pendente para o job de retry
// 5. expurga o backup e o storage com mais dias que a retenção
// 6. limpa as pastas vazias (se CleanupEmptyDir)
//
// O log original nunca é apagado nem alterado: aqui só se copia.
public sealed class LogProcessor
{
    private readonly ILogger<LogProcessor> _logger;
    private readonly CompressorFactory _compressorFactory;
    private readonly IServiceController _serviceController;
    private readonly PendingUploadStore _pendingStore;

    public LogProcessor(
        ILogger<LogProcessor> logger,
        CompressorFactory compressorFactory,
        IServiceController serviceController,
        PendingUploadStore pendingStore)
    {
        _logger = logger;
        _compressorFactory = compressorFactory;
        _serviceController = serviceController;
        _pendingStore = pendingStore;
    }

    // Normaliza as barras do caminho: o config pode trazer "Logs\Secundario"
    // (estilo Windows) e o código precisa rodar em qualquer sistema.
    public static string NormalizePath(string path) =>
        path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

    // O binder de configuração transforma null do JSON em string vazia;
    // vazio aqui significa "não definido".
    private static string? NonEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    // Pasta de destino no storage: caminho próprio do serviço, ou o padrão
    // <StoragePath>/<corretora>/<alias>.
    private static string StorageDirFor(BrokerConfig broker, ServiceConfig service, GlobalSettings global)
    {
        var custom = NonEmpty(service.Operations.CustomStoragePath);
        return Path.GetFullPath(custom is not null
            ? custom
            : Path.Combine(global.StoragePath, broker.Name, service.Alias));
    }

    public async Task<ProcessResult> ProcessAsync(
        BrokerConfig broker,
        ServiceConfig service,
        GlobalSettings global,
        CancellationToken cancellationToken = default)
    {
        // O pipeline é I/O síncrono; o paralelismo vem do orquestrador,
        // que roda cada serviço num Task.Run sob o SemaphoreSlim.
        await Task.CompletedTask;

        var result = new ProcessResult();
        var ops = service.Operations;
        var displayName = $"{broker.Name}/{service.Alias}";

        if (!global.EnableBackup)
        {
            result.Skipped = true;
            return result;
        }

        if (!ops.Backup)
        {
            _logger.LogInformation("{Service}: Backup=false, ignorado no ciclo.", displayName);
            result.Skipped = true;
            return result;
        }

        var logDir = Path.GetFullPath(Path.Combine(
            global.RootPath, broker.Name, service.FolderName, NormalizePath(service.LogSubfolder)));

        if (!Directory.Exists(logDir))
        {
            result.Error = $"Pasta de logs não encontrada: {logDir}";
            return result;
        }

        var stopped = false;
        try
        {
            // 1. Para o serviço antes de mexer nos logs.
            if (service.ControlaServico)
            {
                _serviceController.Stop(service.ServiceName);
                stopped = true;
            }

            // 2. Coleta os .log, pulando as subpastas excluídas.
            var search = service.RecursiveSearch ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            var allFiles = Directory.GetFiles(logDir, "*.log", search);
            var logFiles = allFiles.Where(f => !IsExcluded(logDir, f, ops.ExcludeSubfolders)).ToList();

            if (logFiles.Count == 0)
            {
                _logger.LogInformation("{Service}: nenhum .log para processar.", displayName);
                result.Ok = true;
                return result;
            }

            var backupDir = Path.GetFullPath(Path.Combine(
                global.TempBase, "backup", broker.Name, service.Alias));
            Directory.CreateDirectory(backupDir);

            // Cópia para o backup, mantendo a estrutura de subpastas.
            var copied = new List<string>();
            foreach (var file in logFiles)
            {
                var relative = Path.GetRelativePath(logDir, file);
                var dest = Path.Combine(backupDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, overwrite: true);
                copied.Add(dest);
            }
            result.FilesProcessed = copied.Count;

            // 3. Compactação. O pacote leva a data e a hora da execução
            // no nome para não sobrescrever o da execução anterior.
            string? packagePath = null;
            if (ops.Compact)
            {
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var packageBase = Path.Combine(backupDir, $"{service.Alias}-{stamp}");
                var compressor = _compressorFactory.Create(global.SevenZipPath);
                result.UsedSevenZip = compressor is SevenZipCompressor;
                packagePath = compressor.Compress(copied, packageBase);

                // Depois de compactar, as cópias soltas não fazem mais falta.
                foreach (var file in copied)
                    File.Delete(file);
            }

            // 4. Envio para o storage, com SHA-256 do pacote.
            if (ops.SendToStorage)
            {
                var storageDir = StorageDirFor(broker, service, global);

                try
                {
                    Directory.CreateDirectory(storageDir);

                    if (packagePath is not null)
                    {
                        var dest = Path.Combine(storageDir, Path.GetFileName(packagePath));
                        File.Copy(packagePath, dest, overwrite: true);
                        ChecksumHelper.WriteSha256File(dest);
                        result.FilesSentToStorage = 1;
                    }
                    else
                    {
                        // Sem compactar: envia os arquivos soltos,
                        // mantendo a estrutura de subpastas do backup.
                        foreach (var file in copied)
                        {
                            var relative = Path.GetRelativePath(backupDir, file);
                            var dest = Path.Combine(storageDir, relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                            File.Copy(file, dest, overwrite: true);
                            result.FilesSentToStorage++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Storage fora do ar: o pacote fica registrado como
                    // pendente e o job de retry tenta o envio depois.
                    // O backup já foi feito, então o ciclo não é erro.
                    result.Warning = $"Falha ao enviar para o storage: {ex.Message}. Pacote registrado para retry.";
                    _logger.LogWarning("{Service}: {Warning}", displayName, result.Warning);

                    var pendings = packagePath is not null
                        ? new[] { (packagePath, Path.GetFileName(packagePath), storageDir) }
                        : copied.Select(f => (f, Path.GetFileName(f), storageDir)).ToArray();

                    foreach (var (path, fileName, dir) in pendings)
                    {
                        _pendingStore.Add(new PendingUpload
                        {
                            Broker = broker.Name,
                            Alias = service.Alias,
                            PackagePath = path,
                            StorageDir = dir,
                            FileName = fileName,
                            LastError = ex.Message,
                        });
                    }
                    result.PendingUploads = pendings.Length;
                }
            }

            // 5a. Expurgo do backup.
            if (ops.PurgeBackup)
            {
                var retention = ops.CustomRetentionDaysBkp ?? global.DefaultBackupRetentionDays;
                result.FilesPurged = PurgeOldFiles(backupDir, retention);
            }

            // 5b. Expurgo do storage.
            if (ops.PurgeStorage)
            {
                var retention = ops.CustomStorageRetentionDays ?? global.DefaultStorageRetentionDays;
                var storageDir = StorageDirFor(broker, service, global);

                if (Directory.Exists(storageDir))
                    result.FilesPurgedFromStorage = PurgeOldFiles(storageDir, retention, removeOrphanSha256: true);
            }

            // 6. Limpa as pastas vazias que sobraram.
            if (ops.CleanupEmptyDir)
            {
                RemoveEmptyDirectories(logDir);
                RemoveEmptyDirectories(backupDir);
            }

            result.Ok = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            _logger.LogError(ex, "{Service}: erro no pipeline.", displayName);
            return result;
        }
        finally
        {
            // Reinicia o serviço mesmo se alguma etapa tiver falhado.
            if (stopped && service.RestartAfterBackup)
                _serviceController.Start(service.ServiceName);
        }
    }

    // Tenta de novo os pacotes que ficaram pendentes. Devolve, por
    // serviço, quantos envios deram certo.
    public async Task<List<(string Broker, string Alias, int Retried)>> RetryPendingUploadsAsync(
        AppConfig config,
        CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        var global = config.BackupSettings.GlobalSettings;
        var done = new Dictionary<(string, string), int>();
        var pending = _pendingStore.Load();

        foreach (var upload in pending)
        {
            if (!File.Exists(upload.PackagePath))
            {
                _logger.LogWarning(
                    "Pacote pendente não existe mais, descartando: {Path}", upload.PackagePath);
                _pendingStore.Remove(upload);
                continue;
            }

            // Destino recalculado do config atual: se o caminho do storage
            // foi corrigido depois da falha, o retry usa o caminho novo.
            // Se o serviço sumiu do config, usa o destino gravado.
            var storageDir = upload.StorageDir;
            var broker = config.BackupSettings.Corretoras
                .FirstOrDefault(b => b.Name == upload.Broker);
            var service = broker?.Services
                .FirstOrDefault(s => s.Alias == upload.Alias);
            if (broker is not null && service is not null)
                storageDir = StorageDirFor(broker, service, global);

            try
            {
                Directory.CreateDirectory(storageDir);
                var dest = Path.Combine(storageDir, upload.FileName);
                File.Copy(upload.PackagePath, dest, overwrite: true);

                if (upload.FileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)
                    || upload.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    ChecksumHelper.WriteSha256File(dest);
                }

                _pendingStore.Remove(upload);
                var key = (upload.Broker, upload.Alias);
                done[key] = done.TryGetValue(key, out var count) ? count + 1 : 1;
                _logger.LogInformation(
                    "Retry: {Broker}/{Alias} enviado ao storage: {File}",
                    upload.Broker, upload.Alias, upload.FileName);
            }
            catch (Exception ex)
            {
                upload.Attempts++;
                upload.LastError = ex.Message;
                _pendingStore.Add(upload);
                _logger.LogWarning(
                    "Retry falhou para {File}: {Error}", upload.FileName, ex.Message);
            }
        }

        return done.Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();
    }

    private static bool IsExcluded(string logDir, string file, List<string> excludeSubfolders)
    {
        if (excludeSubfolders.Count == 0)
            return false;

        var relative = Path.GetRelativePath(logDir, file);
        var parts = relative.Split(Path.DirectorySeparatorChar);

        // Exclui o arquivo se alguma parte do caminho for uma subpasta excluída.
        return parts
            .Take(parts.Length - 1)
            .Any(part => excludeSubfolders.Contains(part, StringComparer.OrdinalIgnoreCase));
    }

    // Apaga os arquivos mais velhos que a retenção (em dias).
    // Arquivos .sha256 sem pacote correspondente também são removidos.
    private static int PurgeOldFiles(string folder, int retentionDays, bool removeOrphanSha256 = false)
    {
        if (!Directory.Exists(folder))
            return 0;

        var purged = 0;
        var limit = DateTime.Now.AddDays(-retentionDays);

        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                continue;

            if (File.GetLastWriteTime(file) < limit)
            {
                File.Delete(file);
                purged++;

                var sha = file + ".sha256";
                if (File.Exists(sha))
                    File.Delete(sha);
            }
        }

        if (removeOrphanSha256)
        {
            foreach (var sha in Directory.GetFiles(folder, "*.sha256", SearchOption.AllDirectories))
            {
                var package = sha[..^".sha256".Length];
                if (!File.Exists(package))
                    File.Delete(sha);
            }
        }

        return purged;
    }

    private static void RemoveEmptyDirectories(string root)
    {
        if (!Directory.Exists(root))
            return;

        // Materializa a lista e vai das pastas mais fundas para as rasas,
        // para uma pasta ficar vazia só depois que as filhas sumiram.
        var dirs = Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
            .OrderByDescending(d => d.Count(c => c == Path.DirectorySeparatorChar))
            .ToList();

        foreach (var dir in dirs)
        {
            if (Directory.Exists(dir)
                && Directory.GetFiles(dir).Length == 0
                && Directory.GetDirectories(dir).Length == 0)
            {
                Directory.Delete(dir, recursive: false);
            }
        }
    }
}
