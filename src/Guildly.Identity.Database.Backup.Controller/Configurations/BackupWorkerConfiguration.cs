namespace Guildly.Identity.Database.Backup.Controller.Configurations;

internal class BackupWorkerConfiguration
{
    public string Group { get; set; } = string.Empty;
    
    public string Version { get; set; } = string.Empty;
    
    public string Namespace { get; set; } = string.Empty;
    
    public string Plural { get; set; } = string.Empty;
}