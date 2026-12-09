# log-automation-service

Worker Service em .NET 8 que cuida do ciclo de vida dos logs de vários serviços: copia, compacta com 7-Zip, envia para o storage com SHA-256 e faz o expurgo. Tudo configurado num único `config.json`, organizado por corretora e serviço, e agendado com Quartz — o próprio serviço agenda as execuções, sem depender do Agendador de Tarefas do Windows ou de cron externo.


## O problema

Serviços que rodam o dia todo geram muito log. Se ninguém cuidar, a pasta enche, o disco acaba e, quando dá problema, ninguém acha o log certo. O trabalho manual é sempre o mesmo: copiar, compactar, guardar num lugar seguro e apagar o velho. Este projeto automatiza esse ciclo.

## Arquitetura

```
config.json
    │
    ▼
LogAutomation.Worker ──► Quartz (2 jobs)
    │                        │ RotinaDiariaBackupLogs (02:00)
    │                        │ RetryStoragePendentes (a cada hora, :30)
    ▼
BackupOrchestrator ──► SemaphoreSlim (MaximoParalelismo)
    │                          │ no máximo N serviços ao mesmo tempo
    ▼
LogAutomation.Core (LogProcessor)
    │ 1. para o serviço (se ControlaServico) e reinicia no fim
    │ 2. copia os .log → TempBase/backup/<corretora>/<alias>
    │ 3. compacta em .7z (ou .zip, se o 7-Zip não existir)
    │ 4. envia para o storage + arquivo .sha256 (se SendToStorage)
    │ 5. expurga backup e storage pela retenção (se PurgeBackup/PurgeStorage)
    │ 6. limpa as pastas vazias (se CleanupEmptyDir)
    ▼
data/status.json + data/pending.json ──► LogAutomation.Dashboard (http://localhost:5000)
    ▲
LogAutomation.Generator (gera .log falsos para demonstração)
```

| Projeto | O que faz |
| --- | --- |
| `src/LogAutomation.Core` | Modelos de configuração, o pipeline (`LogProcessor`), compactação (7-Zip/zip), SHA-256, controle de serviço, status e pendências. |
| `src/LogAutomation.Worker` | Worker Service. Jobs do Quartz, orquestrador com semáforo e disparo manual para teste. |
| `src/LogAutomation.Dashboard` | API mínima com uma página simples: status por corretora/serviço e resumo da configuração. |
| `src/LogAutomation.Generator` | Gera arquivos `.log` falsos nas pastas dos serviços, para testar o pipeline. |

## Agendamento (Quartz)

Dois jobs, configurados na seção `Quartz` do `config.json`:

| Job | Cron | O que faz |
| --- | --- | --- |
| `RotinaDiariaBackupLogs` | `0 0 2 * * ?` | O ciclo completo para todos os serviços, todo dia às 02:00. |
| `RetryStoragePendentes` | `0 30 * * * ?` | Tenta de novo os pacotes que não foram para o storage, a cada hora, aos 30 minutos. |

Os dois têm `DisallowConcurrentExecution`: um job nunca roda duas vezes ao mesmo tempo, mesmo se um disparo manual cair no horário do cron. O `JobName` do config decide qual classe executa; um nome desconhecido é ignorado com aviso no log. A próxima execução de cada serviço aparece no `status.json` (campo `NextRun`), calculada da expressão cron.

## Configuração

O arquivo `config.json` fica na raiz do repositório e é o mesmo para os três projetos. Os caminhos relativos dele são resolvidos a partir da pasta onde o arquivo está — dá para rodar com `dotnet run` da raiz, com o exe publicado ou como Windows Service sem mudar nada.

```json
{
  "BackupSettings": {
    "GlobalSettings": {
      "EnableBackup": true,
      "RootPath": "sample-data/servicos",
      "StoragePath": "sample-data/storage",
      "TempBase": "sample-data/temp",
      "SevenZipPath": "C:\\Program Files\\7-Zip\\7z.exe",
      "MaximoParalelismo": 4,
      "DefaultBackupRetentionDays": 7,
      "DefaultStorageRetentionDays": 90,
      "StatusFilePath": "data/status.json",
      "PendingFilePath": "data/pending.json"
    },
    "Corretoras": [
      {
        "Name": "CorretoraA",
        "Services": [
          {
            "ServiceName": "ServicoExemploA",
            "Alias": "ServicoExemploA_Principal",
            "FolderName": "ServicoExemploA",
            "LogSubfolder": "Logs",
            "RecursiveSearch": true,
            "ControlaServico": true,
            "RestartAfterBackup": true,
            "Operations": {
              "Backup": true,
              "Compact": true,
              "SendToStorage": true,
              "PurgeBackup": true,
              "PurgeStorage": true,
              "CleanupEmptyDir": true,
              "CustomRetentionDaysBkp": 5,
              "CustomStorageRetentionDays": 180,
              "CustomStoragePath": null,
              "ExcludeSubfolders": ["Cache", "Temporarios", "Secundario"]
            }
          },
          {
            "ServiceName": "ServicoExemploA",
            "Alias": "ServicoExemploA_Secundario",
            "FolderName": "ServicoExemploA",
            "LogSubfolder": "Logs\\Secundario",
            "RecursiveSearch": false,
            "ControlaServico": true,
            "RestartAfterBackup": true,
            "Operations": {
              "Backup": true,
              "Compact": true,
              "SendToStorage": true,
              "PurgeBackup": true,
              "PurgeStorage": false,
              "CleanupEmptyDir": false,
              "CustomRetentionDaysBkp": 3,
              "CustomStorageRetentionDays": null,
              "CustomStoragePath": null,
              "ExcludeSubfolders": []
            }
          }
        ]
      },
      {
        "Name": "CorretoraB",
        "Services": [
          {
            "ServiceName": "ServicoExemploB",
            "Alias": "ServicoExemploB_Principal",
            "FolderName": "ServicoExemploB",
            "LogSubfolder": "Logs",
            "RecursiveSearch": true,
            "ControlaServico": false,
            "RestartAfterBackup": false,
            "Operations": {
              "Backup": true,
              "Compact": false,
              "SendToStorage": true,
              "PurgeBackup": true,
              "PurgeStorage": true,
              "CleanupEmptyDir": false,
              "CustomRetentionDaysBkp": null,
              "CustomStorageRetentionDays": null,
              "CustomStoragePath": null,
              "ExcludeSubfolders": []
            }
          }
        ]
      }
    ]
  },
  "Quartz": {
    "Jobs": [
      {
        "JobName": "RotinaDiariaBackupLogs",
        "JobGroup": "BackupGroup",
        "TriggerName": "TriggerDiaria02h",
        "CronExpression": "0 0 2 * * ?",
        "Enabled": true,
        "Description": "Ciclo diário de backup, compactação, envio ao storage com SHA-256 e expurgo às 02:00"
      },
      {
        "JobName": "RetryStoragePendentes",
        "JobGroup": "BackupGroup",
        "TriggerName": "TriggerRetryHoraEmHora",
        "CronExpression": "0 30 * * * ?",
        "Enabled": true,
        "Description": "Reverifica pacotes pendentes caso o storage tenha ficado indisponível"
      }
    ]
  }
}
```

### Campos globais

| Campo | O que faz |
| --- | --- |
| `EnableBackup` | `false` desliga o ciclo para todos os serviços. |
| `RootPath` | Raiz das pastas de log. A pasta de um serviço é `<RootPath>/<corretora>/<pasta do serviço>/<subpasta de logs>`. |
| `StoragePath` | Destino final. Aqui é uma pasta local que simula o servidor de storage (caminho local ou UNC), sem nuvem. |
| `TempBase` | Área de trabalho: o backup intermediário fica em `<TempBase>/backup/<corretora>/<alias>`. |
| `SevenZipPath` | Caminho do 7-Zip. Se o executável não existir, usa zip do .NET e avisa no log. |
| `MaximoParalelismo` | Quantos serviços são processados ao mesmo tempo (SemaphoreSlim). |
| `DefaultBackupRetentionDays` | Dias que um arquivo fica no backup antes do expurgo, quando o serviço não define o próprio. No exemplo, 7. |
| `DefaultStorageRetentionDays` | O mesmo, para o storage. No exemplo, 90. |
| `StatusFilePath` | Arquivo JSON onde o Worker grava o status e o Dashboard lê. |
| `PendingFilePath` | Arquivo JSON com os pacotes que não foram para o storage, para o retry. |

### Campos por serviço

| Campo | O que faz |
| --- | --- |
| `ServiceName` | Nome do serviço do Windows. Usado no controle de parar/reiniciar. |
| `Alias` | Identifica o serviço no backup, no storage e no status. Dois serviços podem compartilhar o mesmo `ServiceName` e a mesma pasta, com `Alias` e subpasta diferentes. |
| `FolderName` | Pasta do serviço, abaixo de `<RootPath>/<corretora>`. |
| `LogSubfolder` | Subpasta dos logs, abaixo da pasta do serviço. Pode ser um caminho relativo, ex.: `Logs` ou `Logs\Secundario`. |
| `RecursiveSearch` | `true`: procura `.log` também nas subpastas da pasta de logs. |
| `ControlaServico` | `true`: o pipeline para o serviço antes de processar. |
| `RestartAfterBackup` | `true`: reinicia o serviço depois do backup, mesmo se alguma etapa falhar. |

### Operações (`Operations`)

| Campo | O que faz |
| --- | --- |
| `Backup` | `false`: o serviço é ignorado no ciclo. |
| `Compact` | `true`: compacta os logs num pacote. `false`: deixa os `.log` soltos. |
| `SendToStorage` | `true`: envia o resultado para o storage. |
| `PurgeBackup` | `true`: apaga do backup o que passou da retenção. |
| `PurgeStorage` | `true`: apaga do storage o que passou da retenção. |
| `CleanupEmptyDir` | `true`: remove as pastas vazias que sobrarem no caminho. |
| `CustomRetentionDaysBkp` | Retenção do backup em dias, só para este serviço. `null` usa o padrão global. |
| `CustomStorageRetentionDays` | Retenção do storage em dias, só para este serviço. `null` usa o padrão global. |
| `CustomStoragePath` | Destino próprio no storage. `null` usa `<StoragePath>/<corretora>/<alias>`. |
| `ExcludeSubfolders` | Subpastas ignoradas na coleta, por nome relativo à pasta de logs. No exemplo, o serviço principal exclui `Secundario`, que é a pasta do segundo serviço — sem isso, os logs dele seriam processados duas vezes. |

Exemplos do arquivo acima:

- **CorretoraA / ServicoExemploA_Principal**: o fluxo completo — para e reinicia o serviço, copia (pulando `Cache`, `Temporarios` e `Secundario`), compacta, envia ao storage e expurga. Retenção própria: 5 dias no backup, 180 no storage.
- **CorretoraA / ServicoExemploA_Secundario**: mesma pasta de serviço, outra subpasta de logs (`Logs\Secundario`), sem busca recursiva e sem expurgo do storage.
- **CorretoraB / ServicoExemploB_Principal**: copia sem compactar e envia os arquivos soltos para o storage, com as retenções padrão (7 e 90 dias).

## Paralelismo

O orquestrador roda os serviços com `Task.WhenAll`, mas o `SemaphoreSlim` com o limite de `MaximoParalelismo` garante que no máximo N pipelines estejam ativos ao mesmo tempo. Cada serviço adquire uma vaga antes de começar e devolve no `finally`, mesmo se der erro — sem isso, uma falha travaria as próximas execuções. O limite em vigor aparece no log do ciclo, no `status.json` (`MaxParallelism`) e no painel.

O pipeline em si é I/O síncrono; o orquestrador roda cada serviço num `Task.Run` para o semáforo valer de verdade — sem ele, os serviços rodariam um após o outro na mesma thread.

## Compactação

O 7-Zip é acionado pelo caminho do `SevenZipPath` (`7z.exe a -t7z`), igual ao original. Se o executável não existir naquele caminho, o projeto usa zip (`System.IO.Compression`) e registra um aviso no log — foi assim que o teste rodou neste ambiente, e o comportamento é o mesmo do lado de fora: pacote criado, enviado e verificado do mesmo jeito.

## Controle do serviço

Quando `ControlaServico` é `true`, o pipeline para o serviço antes de mexer nos logs e reinicia depois, quando `RestartAfterBackup` é `true`. A implementação padrão (`SimulatedServiceController`) só registra a intenção no log — ela nunca toca num serviço de verdade. Num ambiente Windows real, troque por uma implementação com `ServiceController` (`System.ServiceProcess.ServiceController`).

## SHA-256 e retry

Cada pacote enviado ao storage vai acompanhado de um arquivo `.sha256` com o hash do pacote, no formato do `sha256sum`. Quando o expurgo apaga um pacote do storage, o `.sha256` dele vai junto; arquivos `.sha256` sem pacote também são removidos.

Se o envio falhar (storage fora do ar, por exemplo), o pacote é registrado em `data/pending.json` e o ciclo segue — o backup já foi feito, então a falha de envio não é erro do ciclo. O job de retry lê esse arquivo e tenta o envio de novo. O destino é recalculado do config atual: se o caminho do storage foi corrigido depois da falha, o retry usa o caminho novo.

## Como rodar

Pré-requisito: .NET 8 SDK.

```bash
# 1. Gerar logs falsos para os serviços de exemplo
dotnet run --project src/LogAutomation.Generator

# 2. Disparar o ciclo diário na hora, sem esperar as 02:00
dotnet run --project src/LogAutomation.Worker -- --run-once

# 3. Disparar o retry dos pacotes pendentes
dotnet run --project src/LogAutomation.Worker -- --run-retry

# 4. Iniciar o Dashboard (em outro terminal)
dotnet run --project src/LogAutomation.Dashboard

# 5. Dashboard com Blazor e Tailwind CSS
dotnet run --project src\LogAutomation.Dashboard.Blazor 
```

Para rodar o Worker no modo normal (aguardando o cron), é só iniciar sem argumentos:

```bash
dotnet run --project src/LogAutomation.Worker
```

Depois de rodar o ciclo uma vez, as pastas ficam assim:

```
sample-data/
  servicos/CorretoraA/ServicoExemploA/Logs/   <- logs falsos gerados
  temp/backup/CorretoraA/ServicoExemploA_Principal/  <- cópias e pacotes
  storage/CorretoraA/ServicoExemploA_Principal/      <- pacotes + .sha256
data/status.json    <- status lido pelo Dashboard
data/pending.json   <- pacotes aguardando retry
```

## Painel

Com o Dashboard no ar, abra http://localhost:5000. A página mostra uma tabela com, por serviço: corretora, status da última execução, último job, última e próxima execução, quantos arquivos foram processados, enviados e expurgados, quantos envios o retry recuperou, quantos estão pendentes e o erro, se houver. Abaixo, o resumo da configuração em vigor e o limite de paralelismo. A página atualiza sozinha a cada 10 segundos. Os mesmos dados estão em `/api/status` e `/api/config`.

## Publicar como Windows Service

O Worker é um exe só: roda como console para depurar e como Windows Service quando instalado (`UseWindowsService`). Para publicar:

```powershell
dotnet publish src/LogAutomation.Worker -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish
```

O `config.json` é publicado junto do exe — ele precisa ficar na mesma pasta, porque os caminhos relativos dele são resolvidos a partir dali. Para instalar e iniciar:

```powershell
sc.exe create LogAutomationService binPath= "C:\caminho\publish\LogAutomation.Worker.exe" start= auto
sc.exe start LogAutomationService
```

Para parar e remover:

```powershell
sc.exe stop LogAutomationService
sc.exe delete LogAutomationService
```

O Dashboard e o Generator continuam como aplicativos de console.

## Decisões

- **O log original nunca é apagado.** O pipeline só copia. Apagar log de produção por automação é o tipo de coisa que só se faz quando todo mundo concorda.
- **Compactação com 7-Zip, com fallback para zip.** A ferramenta original usava 7-Zip; aqui o caminho é configurável e, se o executável não existir, o zip do .NET assume sem quebrar o ciclo.
- **Storage é uma pasta, não nuvem.** A ideia é simular um servidor on-prem. Trocar a pasta por um caminho UNC (`\\servidor\storage`) é só mudar o `StoragePath`.
- **Status e pendências em arquivos JSON.** Simples e suficiente para o Worker, o Dashboard e o retry conversarem sem banco de dados. A escrita usa arquivo temporário + troca atômica, e a atualização do status é feita sob um único lock para dois serviços em paralelo não sobrescreverem um ao outro.
- **Retenção por serviço, com padrão global.** Cada serviço pode ter sua retenção de backup e de storage; `null` usa o padrão global.
