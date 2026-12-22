namespace SonicBoost.Core.Infrastructure;

public static class AppPaths
{
    public const string DataDirectoryOverrideVariable = "SONICBOOST_DATA_DIR";
    public const string BackupDirectoryOverrideVariable = "SONICBOOST_BACKUP_DIR";

    public static string DataDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(DataDirectoryOverrideVariable);
            return string.IsNullOrWhiteSpace(overridden)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SonicBoost")
                : Path.GetFullPath(overridden);
        }
    }

    public static string BackupDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(BackupDirectoryOverrideVariable);
            if (!string.IsNullOrWhiteSpace(overridden))
                return Path.GetFullPath(overridden);
            return Path.Combine(DataDirectory, "Backups");
        }
    }

    public static string LegacyBackupDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SonicBoost", "Backups");

    public static string ProfilesDirectory => Path.Combine(DataDirectory, "Profiles");
}
