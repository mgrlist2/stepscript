using StepScripts.Data;

namespace StepScripts.Services;

public sealed class YouTubeSyncBackgroundService : BackgroundService
{
    private readonly Database _db;
    private readonly YouTubeSyncService _syncService;
    private readonly ILogger<YouTubeSyncBackgroundService> _logger;
    private DateTime _lastSyncAttempt = DateTime.MinValue;

    public YouTubeSyncBackgroundService(
        Database db,
        YouTubeSyncService syncService,
        ILogger<YouTubeSyncBackgroundService> logger)
    {
        _db = db;
        _syncService = syncService;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the web server bind and begin listening immediately before first sync
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);

        try
        {
            var stats = await _db.GetSiteStatsAsync(stoppingToken);
            var settings = await _db.GetSettingsAsync(stoppingToken);
            if (settings.AutoSyncEnabled)
            {
                var needsFullImport = stats.TotalPublicVideos == 0 ||
                    string.IsNullOrWhiteSpace(settings.LastFullImportChannelId) ||
                    !settings.ChannelId.Contains(settings.LastFullImportChannelId, StringComparison.OrdinalIgnoreCase);
                _lastSyncAttempt = DateTime.UtcNow;
                await _syncService.SyncChannelAsync("startup", fullImport: needsFullImport, stoppingToken);

                if (!string.IsNullOrWhiteSpace(settings.SiteBaseUrl))
                    await _syncService.SubscribeWebSubAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during initial YouTube startup sync");
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var settings = await _db.GetSettingsAsync(stoppingToken);
                if (!settings.AutoSyncEnabled) continue;

                var interval = TimeSpan.FromMinutes(Math.Clamp(settings.SyncIntervalMinutes, 1, 1440));
                if (DateTime.UtcNow - _lastSyncAttempt >= interval)
                {
                    _lastSyncAttempt = DateTime.UtcNow;
                    await _syncService.SyncChannelAsync("scheduled", fullImport: false, stoppingToken);

                    // Renew WebSub lease if expiring within 24 hours
                    if (!string.IsNullOrWhiteSpace(settings.SiteBaseUrl) &&
                        (!settings.WebSubLeaseExpiresAt.HasValue ||
                         settings.WebSubLeaseExpiresAt.Value - DateTime.UtcNow < TimeSpan.FromHours(24)))
                    {
                        await _syncService.SubscribeWebSubAsync(stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scheduled backup YouTube sync failed");
            }
        }
    }
}
