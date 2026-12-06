namespace Guildly.Identity.Database.Backup.Controller.Services;

public interface IBackupReconciler
{
    Task ReconcileAsync(string name, CancellationToken cancellationToken);
}