using Microsoft.Extensions.Options;
using ZoomCheck.Backend.Options;
using ZoomCheck.Vision.Audit;

namespace ZoomCheck.Backend.Services;

/// <summary>Deletes vision audit rows past <see cref="VisionOptions.AuditRetentionDays"/> at startup and once a day.</summary>
public sealed class VisionAuditRetentionService(
    IVisionAuditStore audit,
    IOptions<VisionOptions> options,
    TimeProvider clock,
    ILogger<VisionAuditRetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), clock);
        do
        {
            try
            {
                var removed = await audit.PurgeOlderThanAsync(clock.GetUtcNow() - options.Value.AuditRetention, stoppingToken);
                if (removed > 0)
                {
                    logger.LogInformation("Vision audit retention removed {Count} rows older than {Days} days.", removed, options.Value.AuditRetention.TotalDays);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Vision audit retention could not run; it retries in a day or at the next start.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
