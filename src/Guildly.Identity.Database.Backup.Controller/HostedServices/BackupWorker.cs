using System.Net;
using System.Text.Json;
using Guildly.Identity.Database.Backup.Controller.Configurations;
using Guildly.Identity.Database.Backup.Controller.Services;
using k8s;
using k8s.Autorest;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Guildly.Identity.Database.Backup.Controller.HostedServices;

internal class BackupWorker : BackgroundService
{
    private readonly IBackupReconciler _reconciler;
    private readonly IKubernetes _api;
    private readonly ILogger<BackupWorker> _logger;
    
    private readonly BackupWorkerConfiguration _configuration;

    public BackupWorker(IKubernetes api,
                        IBackupReconciler reconciler,
                        ILogger<BackupWorker> logger, IOptions<BackupWorkerConfiguration> configuration)
    {
        _reconciler = reconciler;
        _api = api;
        _logger = logger;
        _configuration = configuration.Value;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        _logger.LogInformation("Watching DatabaseBackup resources in {Namespace}", _configuration.Namespace);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WatchOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpOperationException ex)
                when (ex.Response?.StatusCode == HttpStatusCode.Gone)
            {
                _logger.LogWarning("Watch resourceVersion expired; relisting");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Watch cycle failed; relisting after a short delay");
            }

            // Avoid a tight retry loop on API failures.
            if (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }

    private async Task WatchOnceAsync(CancellationToken cancellationToken)
    {
        var custom = _api.CustomObjects;

        using var snapshot = await custom
            .ListNamespacedCustomObjectWithHttpMessagesAsync<JsonElement>(
                _configuration.Group,
                _configuration.Version,
                _configuration.Namespace,
                _configuration.Plural,
                cancellationToken: cancellationToken);

        var resourceVersion = snapshot.Body
            .GetProperty("metadata")
            .GetProperty("resourceVersion")
            .GetString()
            ?? throw new InvalidOperationException("List has no resourceVersion");

        // The initial list also acts as a periodic full reconciliation.
        foreach (var item in snapshot.Body
            .GetProperty("items")
            .EnumerateArray())
        {
            await ReconcileSafelyAsync(
                item.GetProperty("metadata")
                    .GetProperty("name")
                    .GetString()!,
                cancellationToken); 
        }

        using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        watchCts.CancelAfter(TimeSpan.FromSeconds(45));

        try
        {
            using var response = await custom
                .ListNamespacedCustomObjectWithHttpMessagesAsync<JsonElement>(
                    _configuration.Group,
                    _configuration.Version,
                    _configuration.Namespace,
                    _configuration.Plural,
                    resourceVersion: resourceVersion,
                    timeoutSeconds: 30,
                    watch: true,
                    cancellationToken: watchCts.Token);

            var changes = Task.FromResult(response)
                .WatchAsync<JsonElement, JsonElement>(
                    error => _logger.LogWarning(
                        error,
                        "Watch error; next cycle will relist"),
                    watchCts.Token);

            await foreach (var (type, item) in changes)
            {
                if (type is WatchEventType.Added
                    or WatchEventType.Modified
                    or WatchEventType.Deleted)
                {
                    var name = item
                        .GetProperty("metadata")
                        .GetProperty("name")
                        .GetString()!;

                    _logger.LogInformation(
                        "{EventType} {Name}",
                        type,
                        name);

                    await ReconcileSafelyAsync(name, watchCts.Token);
                }
                else if (type == WatchEventType.Error)
                {
                    _logger.LogWarning("Watch returned an error event; relisting");

                    break;
                }
            }
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested && watchCts.Token.IsCancellationRequested)
        {
            // A bounded watch guarantees periodic reconciliation even without events.
        }
    }

    private async Task ReconcileSafelyAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await _reconciler.ReconcileAsync(name, cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Reconciliation failed for {Namespace}/{Name}; will retry on next event or list",
                _configuration.Namespace,
                name);
        }
    }
}