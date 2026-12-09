using System.Text.Json;
using LogAutomation.Core;

// Gera arquivos .log falsos nas pastas de cada serviço do config.json,
// só para demonstrar o pipeline sem nenhum dado real.
//
// Uso (a partir da raiz do repositório):
//   dotnet run --project src/LogAutomation.Generator
//   dotnet run --project src/LogAutomation.Generator -- --files 10
//   dotnet run --project src/LogAutomation.Generator -- --config outro-config.json
//
// Além dos logs normais, gera arquivos nas subpastas excluídas
// (ExcludeSubfolders) e numa subpasta aninhada, para provar que o
// pipeline pula as excluídas e acha os logs recursivos.

var configPath = ConfigLocator.FindConfigFile();
var filesPerService = 5;

for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--config" && i + 1 < args.Length) configPath = args[++i];
    if (args[i] == "--files" && i + 1 < args.Length) filesPerService = int.Parse(args[++i]);
}

// Os caminhos relativos do config apontam para a pasta onde ele está.
ConfigLocator.UseConfigDirectory(configPath);

if (!File.Exists(configPath))
{
    Console.WriteLine($"Arquivo de configuração não encontrado: {Path.GetFullPath(configPath)}");
    return 1;
}

var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
var config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(configPath), jsonOptions)
    ?? new AppConfig();

// Pastas de log de todos os serviços: o gerador não cria arquivos de
// demonstração de "excluída" dentro da pasta de outro serviço.
// (No exemplo, a pasta Secundario é a fonte do segundo serviço,
// mesmo sendo excluída para o primeiro.)
var pastasDeLog = config.BackupSettings.Corretoras
    .SelectMany(b => b.Services.Select(s => Path.GetFullPath(Path.Combine(
        config.BackupSettings.GlobalSettings.RootPath,
        b.Name,
        s.FolderName,
        LogProcessor.NormalizePath(s.LogSubfolder)))))
    .ToHashSet(StringComparer.OrdinalIgnoreCase);

// Linhas genéricas, sem nenhum conteúdo real de log.
var mensagens = new[]
{
    ("INFO", "Serviço iniciado"),
    ("INFO", "Processando lote de mensagens"),
    ("INFO", "Conexão com o banco estabelecida"),
    ("INFO", "Lote processado com sucesso"),
    ("INFO", "Verificação de saúde concluída"),
    ("WARN", "Tempo de resposta alto: 820ms"),
    ("WARN", "Fila com 150 mensagens aguardando"),
    ("ERROR", "Falha ao conectar no serviço externo, tentando novamente"),
    ("ERROR", "Timeout ao processar mensagem, descartada após 3 tentativas"),
};

var random = new Random();

void GerarLogs(string pasta, string alias, int quantidade)
{
    Directory.CreateDirectory(pasta);

    for (var f = 0; f < quantidade; f++)
    {
        var stamp = DateTime.Now.AddMinutes(-random.Next(0, 600)).ToString("yyyyMMdd-HHmmss");
        var fileName = Path.Combine(pasta, $"{alias}-{stamp}-{f + 1:00}.log");
        var lines = random.Next(20, 60);
        var start = DateTime.Now.AddHours(-random.Next(1, 12));

        using var writer = new StreamWriter(fileName);
        for (var l = 0; l < lines; l++)
        {
            var (level, message) = mensagens[random.Next(mensagens.Length)];
            writer.WriteLine($"{start.AddSeconds(l * 5):yyyy-MM-dd HH:mm:ss} [{level}] [{alias}] {message}");
        }
    }
}

foreach (var broker in config.BackupSettings.Corretoras)
{
    foreach (var service in broker.Services)
    {
        var logPath = Path.GetFullPath(Path.Combine(
            config.BackupSettings.GlobalSettings.RootPath,
            broker.Name,
            service.FolderName,
            LogProcessor.NormalizePath(service.LogSubfolder)));

        GerarLogs(logPath, service.Alias, filesPerService);
        Console.WriteLine($"{broker.Name}/{service.Alias}: {filesPerService} arquivo(s) gerado(s) em {logPath}");

        // Arquivos nas subpastas excluídas: o pipeline deve ignorá-los.
        // Pula quando a subpasta é a fonte de outro serviço.
        foreach (var excluded in service.Operations.ExcludeSubfolders)
        {
            var pastaExcluida = Path.GetFullPath(Path.Combine(logPath, excluded));
            if (pastasDeLog.Contains(pastaExcluida))
            {
                Console.WriteLine($"  (excluída) {excluded}: é a pasta de outro serviço, sem arquivos de demonstração");
                continue;
            }

            GerarLogs(pastaExcluida, service.Alias, 2);
            Console.WriteLine($"  (excluída) {excluded}: 2 arquivo(s) gerado(s), devem ser ignorados");
        }

        // Subpasta aninhada: só aparece no backup quando RecursiveSearch é true.
        if (service.RecursiveSearch)
        {
            GerarLogs(Path.Combine(logPath, "Subpasta"), service.Alias, 2);
            Console.WriteLine("  (recursiva) Subpasta: 2 arquivo(s) gerado(s)");
        }
    }
}

Console.WriteLine("Pronto. Rode o Worker para processar esses logs.");
return 0;
