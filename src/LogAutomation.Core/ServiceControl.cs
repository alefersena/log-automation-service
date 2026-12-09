using Microsoft.Extensions.Logging;

namespace LogAutomation.Core;

// Controle do serviço do Windows antes e depois do backup.
// A implementação padrão só registra a intenção no log: ela nunca toca
// num serviço de verdade. Num ambiente Windows real, troque por uma
// implementação que use ServiceController
// (System.ServiceProcess.ServiceController) — Stop() antes do backup,
// Start() depois, quando RestartAfterBackup for true.
public interface IServiceController
{
    void Stop(string serviceName);
    void Start(string serviceName);
}

public sealed class SimulatedServiceController : IServiceController
{
    private readonly ILogger<SimulatedServiceController> _logger;

    public SimulatedServiceController(ILogger<SimulatedServiceController> logger)
    {
        _logger = logger;
    }

    public void Stop(string serviceName) =>
        _logger.LogInformation(
            "[simulado] Parar o serviço {Service} antes do backup. " +
            "Num ambiente real, aqui vai ServiceController.Stop().",
            serviceName);

    public void Start(string serviceName) =>
        _logger.LogInformation(
            "[simulado] Iniciar o serviço {Service} após o backup. " +
            "Num ambiente real, aqui vai ServiceController.Start().",
            serviceName);
}
