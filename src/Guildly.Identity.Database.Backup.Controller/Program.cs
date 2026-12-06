using Guildly.Identity.Database.Backup.Controller.Configurations;
using Guildly.Identity.Database.Backup.Controller.HostedServices;
using Guildly.Identity.Database.Backup.Controller.Services;
using k8s;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<BackupWorkerConfiguration>(builder.Configuration.GetRequiredSection("BackupWorker"));

builder.Services.AddSingleton<IKubernetes>(_ => new Kubernetes(KubernetesClientConfiguration.InClusterConfig()));

builder.Services.AddSingleton<IBackupReconciler, BackupReconciler>();
builder.Services.AddSingleton<ICronJobFactory, CronJobFactory>();
builder.Services.AddHostedService<BackupWorker>();

await builder.Build().RunAsync();