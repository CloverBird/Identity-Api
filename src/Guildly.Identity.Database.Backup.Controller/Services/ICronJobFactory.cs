using System.Text.Json;
using k8s.Models;

namespace Guildly.Identity.Database.Backup.Controller.Services;

public interface ICronJobFactory
{
    V1CronJob Create(string name, string uid, JsonElement spec);
    
    bool ManagedFieldsMatch(V1CronJob existing, V1CronJob desired);
    
    void CopyManagedFields(V1CronJob existing, V1CronJob desired);
}