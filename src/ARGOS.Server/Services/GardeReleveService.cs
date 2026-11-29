namespace Argos.Server.Services;

/// <summary>
/// Relève de garde : chaque minute, remet disponibles dans ADAGIO REMISE les engins rendus indisponibles
/// (« Non armé ») par une feuille de garde dont la garde est terminée (lendemain 7 h 30, heure de Paris).
/// </summary>
public sealed class GardeReleveService(RemiseService remise, ILogger<GardeReleveService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                var released = await remise.ReleaseEndedGardesAsync(DateTimeOffset.UtcNow);
                if (released > 0)
                    logger.LogInformation("Relève de garde : {Count} engin(s) non armé(s) remis disponibles.", released);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Relève de garde : remise à disponible impossible.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
