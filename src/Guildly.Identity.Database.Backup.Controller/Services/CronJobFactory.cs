using System.Text.Json;
using Guildly.Identity.Database.Backup.Controller.Configurations;
using k8s.Models;
using Microsoft.Extensions.Options;

namespace Guildly.Identity.Database.Backup.Controller.Services;

internal class CronJobFactory : ICronJobFactory
{
    private const string BackupImage = "postgres:18.1";
    private const string VolumeName = "backup-storage";
    private const string MountPath = "/backups";
    
    private readonly BackupWorkerConfiguration _configuration;

    public CronJobFactory(IOptions<BackupWorkerConfiguration> configuration)
    {
        _configuration = configuration.Value;
    }

    private const string BackupScript = """
                                        set -eu
                                        umask 077
                                        tmp=$(mktemp "/backups/backup-$(date -u +%Y%m%dT%H%M%SZ)-XXXXXX")
                                        trap 'rm -f -- "$tmp"' EXIT
                                        trap 'exit 1' HUP INT TERM
                                        pg_dump -Fc -f "$tmp"
                                        final="$tmp.dump"
                                        mv -- "$tmp" "$final"
                                        printf 'Backup created: %s\n' "$final"
                                        """;

    public V1CronJob Create(string name, string uid, JsonElement spec)
    {
        var schedule = spec.GetProperty("schedule").GetString()!;

        var timeZone = spec.TryGetProperty("timeZone", out var tz)
            ? tz.GetString() ?? "Etc/UTC"
            : "Etc/UTC";

        var secretName = spec.GetProperty("connectionSecretName").GetString()!;

        var pvcName = spec.GetProperty("backupPVCName").GetString()!;

        return new V1CronJob
        {
            ApiVersion = "batch/v1",
            Kind = "CronJob",

            Metadata = new V1ObjectMeta
            {
                Name = name,
                NamespaceProperty = _configuration.Namespace,

                OwnerReferences = new List<V1OwnerReference>
                {
                    new()
                    {
                        ApiVersion = $"{_configuration.Group}/{_configuration.Version}",

                        Kind = "DatabaseBackup",
                        Name = name,
                        Uid = uid,
                        Controller = true
                    }
                }
            },

            Spec = new V1CronJobSpec
            {
                Schedule = schedule,
                TimeZone = timeZone,
                ConcurrencyPolicy = "Forbid",

                JobTemplate = new V1JobTemplateSpec
                {
                    Spec = new V1JobSpec
                    {
                        BackoffLimit = 0,

                        Template = new V1PodTemplateSpec
                        {
                            Spec = new V1PodSpec
                            {
                                RestartPolicy = "Never",
                                AutomountServiceAccountToken = false,

                                Containers = new List<V1Container>
                                {
                                    new()
                                    {
                                        Name = "backup",
                                        Image = BackupImage,
                                        ImagePullPolicy = "IfNotPresent",

                                        Command = new List<string>
                                        {
                                            "/bin/sh",
                                            "-c"
                                        },

                                        Args = new List<string>
                                        {
                                            BackupScript.Replace("\r\n", "\n")
                                        },

                                        EnvFrom = new List<V1EnvFromSource>
                                        {
                                            new()
                                            {
                                                SecretRef = new V1SecretEnvSource 
                                                {
                                                    Name = secretName
                                                }
                                            }
                                        },

                                        VolumeMounts = new List<V1VolumeMount>
                                        {
                                            new()
                                            {
                                                Name = VolumeName,
                                                MountPath = MountPath
                                            }
                                        }
                                    }
                                },

                                Volumes = new List<V1Volume>
                                {
                                    new()
                                    {
                                        Name = VolumeName,

                                        PersistentVolumeClaim = new V1PersistentVolumeClaimVolumeSource
                                        {
                                            ClaimName = pvcName
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        };
    }

    public bool ManagedFieldsMatch(V1CronJob existing, V1CronJob desired)
    {
        var actualJob = existing.Spec.JobTemplate.Spec;
        var wantedJob = desired.Spec.JobTemplate.Spec;

        var actualPod = actualJob.Template.Spec;
        var wantedPod = wantedJob.Template.Spec;

        if (existing.Spec.Schedule != desired.Spec.Schedule ||
            existing.Spec.TimeZone != desired.Spec.TimeZone ||
            existing.Spec.ConcurrencyPolicy != desired.Spec.ConcurrencyPolicy ||
            actualJob.BackoffLimit != wantedJob.BackoffLimit ||
            actualPod.RestartPolicy != wantedPod.RestartPolicy ||
            actualPod.AutomountServiceAccountToken != wantedPod.AutomountServiceAccountToken ||
            actualPod.Containers.Count != 1 ||
            actualPod.Volumes?.Count != 1)
        {
            return false;
        }

        var actual = actualPod.Containers[0];
        var wanted = wantedPod.Containers[0];

        return actual.Name == wanted.Name &&
               actual.Image == wanted.Image &&
               actual.ImagePullPolicy == wanted.ImagePullPolicy &&
               actual.Command?.SequenceEqual(wanted.Command) == true &&
               actual.Args?.SequenceEqual(wanted.Args) == true &&
               (actual.Env?.Count ?? 0) == 0 &&
               actual.EnvFrom?.Count == 1 &&
               actual.EnvFrom[0].SecretRef?.Name == wanted.EnvFrom[0].SecretRef.Name &&
               string.IsNullOrEmpty(actual.EnvFrom[0].Prefix) &&
               actual.EnvFrom[0].ConfigMapRef is null &&
               actual.EnvFrom[0].SecretRef?.Optional != true &&
               actual.VolumeMounts?.Count == 1 &&
               actual.VolumeMounts[0].Name == VolumeName &&
               actual.VolumeMounts[0].MountPath == MountPath &&
               actual.VolumeMounts[0].ReadOnlyProperty != true &&
               string.IsNullOrEmpty(actual.VolumeMounts[0].SubPath) &&
               string.IsNullOrEmpty(actual.VolumeMounts[0].SubPathExpr) &&
               actualPod.Volumes![0].Name == VolumeName &&
               actualPod.Volumes[0].PersistentVolumeClaim?.ClaimName == wantedPod.Volumes[0].PersistentVolumeClaim.ClaimName &&
               actualPod.Volumes[0].PersistentVolumeClaim?.ReadOnlyProperty != true;
    }

    public void CopyManagedFields(V1CronJob existing, V1CronJob desired)
    {
        existing.Spec.Schedule = desired.Spec.Schedule;
        existing.Spec.TimeZone = desired.Spec.TimeZone;
        existing.Spec.ConcurrencyPolicy = desired.Spec.ConcurrencyPolicy;

        var targetJob = existing.Spec.JobTemplate.Spec;
        var sourceJob = desired.Spec.JobTemplate.Spec;

        targetJob.BackoffLimit = sourceJob.BackoffLimit;

        var targetPod = targetJob.Template.Spec;
        var sourcePod = sourceJob.Template.Spec;

        targetPod.RestartPolicy = sourcePod.RestartPolicy;

        targetPod.AutomountServiceAccountToken = sourcePod.AutomountServiceAccountToken;

        targetPod.Containers = sourcePod.Containers;
        targetPod.Volumes = sourcePod.Volumes;
    }
}