namespace LogAutomation.Core;

// Configuração lida do config.json. Estrutura:
//   BackupSettings.GlobalSettings — caminhos e padrões globais
//   BackupSettings.Corretoras[]   — cada corretora tem seus serviços
//   Quartz.Jobs[]                 — os agendamentos (expressão cron)
// O arquivo é o mesmo para Worker, Dashboard e Generator: fica na raiz
// do repositório e é referenciado como link nos projetos.
public sealed class AppConfig
{
    public BackupSettings BackupSettings { get; set; } = new();
    public QuartzSettings Quartz { get; set; } = new();
}

public sealed class BackupSettings
{
    public GlobalSettings GlobalSettings { get; set; } = new();
    public List<BrokerConfig> Corretoras { get; set; } = new();
}

public sealed class GlobalSettings
{
    // false: o ciclo não roda para nenhum serviço.
    public bool EnableBackup { get; set; } = true;

    // Raiz das pastas de log. A pasta de um serviço é:
    // <RootPath>/<corretora>/<pasta do serviço>/<subpasta de logs>.
    public string RootPath { get; set; } = "sample-data/servicos";

    // o servidor de storage (caminho local ou UNC, sem nuvem).
    public string StoragePath { get; set; } = "sample-data/storage";

    // Área de trabalho do serviço: backup intermediário e pacotes.
    public string TempBase { get; set; } = "sample-data/temp";

    // Caminho do 7-Zip. Se o executável não existir, o projeto usa
    // zip (System.IO.Compression) e avisa no log.
    public string SevenZipPath { get; set; } = @"C:\Program Files\7-Zip\7z.exe";

    // Quantos serviços podem ser processados ao mesmo tempo.
    // O limite é aplicado com SemaphoreSlim no orquestrador.
    public int MaximoParalelismo { get; set; } = 4;

    // Retenção padrão, em dias, quando o serviço não define a própria.
    public int DefaultBackupRetentionDays { get; set; } = 7;
    public int DefaultStorageRetentionDays { get; set; } = 90;

    // Arquivo onde o Worker grava o status e o Dashboard lê.
    public string StatusFilePath { get; set; } = "data/status.json";

    // Arquivo onde ficam os pacotes que não conseguiram ir para o storage,
    // para o job de retry tentar de novo depois.
    public string PendingFilePath { get; set; } = "data/pending.json";
}

public sealed class BrokerConfig
{
    public string Name { get; set; } = string.Empty;
    public List<ServiceConfig> Services { get; set; } = new();
}

public sealed class ServiceConfig
{
    public string ServiceName { get; set; } = string.Empty;

    // Identifica o serviço no backup, no storage e no status.
    // Dois serviços podem compartilhar o mesmo ServiceName e a mesma
    // pasta, com Alias e subpasta de logs diferentes.
    public string Alias { get; set; } = string.Empty;

    // Pasta do serviço, abaixo de <RootPath>/<corretora>.
    public string FolderName { get; set; } = string.Empty;

    // Subpasta dos logs, abaixo da pasta do serviço. Pode ser um
    // caminho relativo, ex.: "Logs" ou "Logs\\Secundario".
    public string LogSubfolder { get; set; } = "Logs";

    // true: procura .log também nas subpastas da pasta de logs.
    public bool RecursiveSearch { get; set; } = true;

    // true: o pipeline para o serviço antes de processar e reinicia
    // depois (quando RestartAfterBackup é true). Na versão genérica
    // o controle é simulado: só registra a intenção no log.
    public bool ControlaServico { get; set; } = false;
    public bool RestartAfterBackup { get; set; } = false;

    public OperationsConfig Operations { get; set; } = new();
}

public sealed class OperationsConfig
{
    // false: o serviço é ignorado no ciclo.
    public bool Backup { get; set; } = true;

    // true: compacta os logs num pacote. false: deixa os .log soltos.
    public bool Compact { get; set; } = true;

    // true: envia o resultado para o storage.
    public bool SendToStorage { get; set; } = true;

    // true: apaga do backup o que passou da retenção.
    public bool PurgeBackup { get; set; } = true;

    // true: apaga do storage o que passou da retenção.
    public bool PurgeStorage { get; set; } = true;

    // true: remove as pastas vazias que sobrarem no caminho.
    public bool CleanupEmptyDir { get; set; } = false;

    // null usa o padrão global.
    public int? CustomRetentionDaysBkp { get; set; }
    public int? CustomStorageRetentionDays { get; set; }

    // null usa <StoragePath>/<corretora>/<alias>.
    public string? CustomStoragePath { get; set; }

    // Subpastas ignoradas na coleta (nomes relativos à pasta de logs).
    public List<string> ExcludeSubfolders { get; set; } = new();
}

public sealed class QuartzSettings
{
    public List<QuartzJobConfig> Jobs { get; set; } = new();
}

public sealed class QuartzJobConfig
{
    public string JobName { get; set; } = string.Empty;
    public string JobGroup { get; set; } = string.Empty;
    public string TriggerName { get; set; } = string.Empty;

    // Expressão cron do Quartz (segundos primeiro). Ex.: "0 0 2 * * ?".
    public string CronExpression { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string Description { get; set; } = string.Empty;
}
