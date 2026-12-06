using System.Net;
using System.Text.Json;
using Guildly.Identity.Database.Backup.Controller.Configurations;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Guildly.Identity.Database.Backup.Controller.Services;

internal class BackupReconciler : IBackupReconciler
{
    private readonly IKubernetes _api;
    private readonly ILogger<BackupReconciler> _logger;
    
    private readonly ICronJobFactory _cronJobFactory;
    
    private readonly BackupWorkerConfiguration _configuration;

    public BackupReconciler(IOptions<BackupWorkerConfiguration> configuration,
                            IKubernetes api,
                            ILogger<BackupReconciler> logger, 
                            ICronJobFactory cronJobFactory)
    {
        _api = api;
        _logger = logger;
        _cronJobFactory = cronJobFactory;
        _configuration = configuration.Value;
    }

    public async Task ReconcileAsync(string name, CancellationToken ct)
    {
        JsonElement backup;

        try
        {
            using var response = await _api.CustomObjects
                .GetNamespacedCustomObjectWithHttpMessagesAsync<JsonElement>(
                    _configuration.Group,
                    _configuration.Version,
                    _configuration.Namespace,
                    _configuration.Plural,
                    name,
                    cancellationToken: ct);

            backup = response.Body.Clone();
        }
        catch (HttpOperationException ex)
            when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            // Kubernetes garbage collection removes owned resources.
            return;
        }

        var metadata = backup.GetProperty("metadata");

        if (metadata.TryGetProperty("deletionTimestamp", out var deletionTimestamp) &&
            deletionTimestamp.ValueKind != JsonValueKind.Null)
        {
            return;
        }

        if (name.Length > 52)
        {
            _logger.LogError("DatabaseBackup name {Name} exceeds the CronJob name limit of 52 characters", name);

            return;
        }

        var uid = metadata.GetProperty("uid").GetString()!;

        var desired = _cronJobFactory.Create(name, uid, backup.GetProperty("spec"));

        V1CronJob existing;

        try
        {
            existing = await _api.BatchV1.ReadNamespacedCronJobAsync(
                    name,
                    _configuration.Namespace,
                    cancellationToken: ct);
        }
        catch (HttpOperationException ex)
            when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            try
            {
                await _api.BatchV1.CreateNamespacedCronJobAsync(
                    desired,
                    _configuration.Namespace,
                    cancellationToken: ct);

                _logger.LogInformation("Created CronJob {Name}", name);
            }
            catch (HttpOperationException conflict)
                when (conflict.Response?.StatusCode == HttpStatusCode.Conflict)
            {
                _logger.LogWarning("CronJob {Name} appeared concurrently; will recheck ownership", name);
            }

            return;
        }

        var isOwned =
            existing.Metadata.OwnerReferences?.Any(owner =>
                owner.Uid == uid &&
                owner.Name == name &&
                owner.Kind == "DatabaseBackup" &&
                owner.ApiVersion == $"{_configuration.Group}/{_configuration.Version}" &&
                owner.Controller == true) == true;

        if (!isOwned)
        {
            _logger.LogWarning("Ownership conflict: CronJob {Name} is not controlled by this DatabaseBackup", name);

            return;
        }

        if (existing.Metadata.DeletionTimestamp is not null)
            return;

        if (_cronJobFactory.ManagedFieldsMatch(existing, desired))
            return;

        // Preserve the existing resourceVersion, UID, metadata and unmanaged outer fields.
        _cronJobFactory.CopyManagedFields(existing, desired);

        try
        {
            await _api.BatchV1.ReplaceNamespacedCronJobAsync(
                existing,
                name,
                _configuration.Namespace,
                cancellationToken: ct);

            _logger.LogInformation(
                "Updated CronJob {Name}; schedule={Schedule}",
                name,
                desired.Spec.Schedule);
        }
        catch (HttpOperationException ex)
            when (ex.Response?.StatusCode is
                HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            _logger.LogWarning("CronJob {Name} changed concurrently; will reconcile again", name);
        }
    }
}