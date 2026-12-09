using LogAutomation.Core;

// Localiza o config.json e faz os caminhos relativos dele apontarem
// para a pasta onde ele está.
var configPath = ConfigLocator.UseConfigDirectory(ConfigLocator.FindConfigFile());

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5000");
builder.Configuration.AddJsonFile(configPath, optional: false, reloadOnChange: true);

var app = builder.Build();

// O caminho do status vem do próprio config.json e é relativo
// ao diretório de onde o processo foi iniciado (a raiz do repositório).
var appConfig = app.Configuration.Get<AppConfig>() ?? new AppConfig();
var statusStore = new StatusStore(appConfig.BackupSettings.GlobalSettings.StatusFilePath);

// de cada serviço e um resumo da configuração, atualizada sozinha.
const string dashboardHtml = """
<!DOCTYPE html>
<html lang="pt-BR">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Log Automation - Painel</title>
<style>
  body { font-family: system-ui, sans-serif; margin: 2rem auto; max-width: 1100px; padding: 0 1rem; color: #1c1c1c; }
  h1 { font-size: 1.4rem; }
  table { border-collapse: collapse; width: 100%; margin-top: 1rem; }
  th, td { border: 1px solid #ccc; padding: 0.5rem; text-align: left; font-size: 0.9rem; }
  th { background: #f0f0f0; }
  .ok { color: #1a7f37; font-weight: bold; }
  .erro { color: #b3261e; font-weight: bold; }
  .muted { color: #666; font-size: 0.85rem; }
  pre { background: #f6f6f6; padding: 1rem; overflow-x: auto; font-size: 0.85rem; }
</style>
</head>
<body>
  <h1>Log Automation | Painel</h1>
  <p class="muted">Atualizado em <span id="atualizado">-</span> · paralelismo máximo: <span id="paralelismo">-</span> serviço(s) por vez · atualiza sozinho a cada 10 segundos.</p>

  <table>
    <thead>
      <tr><th>Corretora</th><th>Serviço</th><th>Status</th><th>Último job</th><th>Última execução</th><th>Próxima</th><th>Processados</th><th>Enviados</th><th>Expurgados</th><th>Retry</th><th>Pendentes</th><th>Erro</th></tr>
    </thead>
    <tbody id="linhas"><tr><td colspan="12">Carregando…</td></tr></tbody>
  </table>

  <h2>Configuração atual</h2>
  <pre id="config">Carregando…</pre>

  <script>
    function fmt(iso) {
      if (!iso) return '-';
      const d = new Date(iso);
      return isNaN(d) ? iso : d.toLocaleString('pt-BR');
    }
    async function refresh() {
      const status = await (await fetch('/api/status')).json();
      document.getElementById('atualizado').textContent = fmt(status.generatedAt);
      document.getElementById('paralelismo').textContent = status.maxParallelism ?? '-';
      const corpo = document.getElementById('linhas');
      corpo.innerHTML = (status.services || []).map(s => `
        <tr>
          <td>${s.broker}</td>
          <td>${s.name}</td>
          <td class="${s.status === 'OK' ? 'ok' : (s.status === 'Erro' ? 'erro' : '')}">${s.status}</td>
          <td>${s.lastJob || '-'}</td>
          <td>${fmt(s.lastRun)}</td>
          <td>${fmt(s.nextRun)}</td>
          <td>${s.filesProcessed}</td>
          <td>${s.filesSentToStorage}</td>
          <td>${s.filesPurged + (s.filesPurgedFromStorage ? ' (+' + s.filesPurgedFromStorage + ' storage)' : '')}</td>
          <td>${s.retriedUploads}</td>
          <td>${s.pendingUploads}</td>
          <td>${s.lastError || '-'}</td>
        </tr>`).join('') || '<tr><td colspan="12">Nenhum serviço executado ainda. Inicie o Worker.</td></tr>';

      const config = await (await fetch('/api/config')).json();
      document.getElementById('config').textContent = JSON.stringify(config, null, 2);
    }
    refresh();
    setInterval(refresh, 10000);
  </script>
</body>
</html>
""";

app.MapGet("/", () => Results.Content(dashboardHtml, "text/html; charset=utf-8"));

app.MapGet("/api/status", () => Results.Json(statusStore.Load()));

app.MapGet("/api/config", () =>
{
    var config = app.Configuration.Get<AppConfig>() ?? new AppConfig();
    var global = config.BackupSettings.GlobalSettings;
    return Results.Json(new
    {
        global = new
        {
            global.EnableBackup,
            global.RootPath,
            global.StoragePath,
            global.TempBase,
            global.SevenZipPath,
            global.MaximoParalelismo,
            global.DefaultBackupRetentionDays,
            global.DefaultStorageRetentionDays,
        },
        corretoras = config.BackupSettings.Corretoras.Select(b => new
        {
            b.Name,
            services = b.Services.Select(s => new
            {
                s.ServiceName,
                s.Alias,
                s.FolderName,
                s.LogSubfolder,
                s.RecursiveSearch,
                s.ControlaServico,
                s.RestartAfterBackup,
                operations = s.Operations,
            }),
        }),
        quartz = config.Quartz.Jobs.Select(j => new
        {
            j.JobName,
            j.JobGroup,
            j.TriggerName,
            j.CronExpression,
            j.Enabled,
            j.Description,
        }),
    });
});

app.Run();
