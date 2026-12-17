namespace EquipLink;

/// <summary>
/// The app's visible name and data folder, kept in one place for modified builds.
/// A modified build that people run next to the original should change both values, so the
/// two keep separate settings, logs and windows instead of overwriting each other's settings.json.
/// Internal identifiers stay "EquipLink" on purpose: the saved-password encryption entropy
/// (CredentialProtector), PuTTY session name prefixes and embedded resource names. Changing the
/// encryption identity would make every saved password unreadable.
/// </summary>
public static class Product
{
    /// <summary>Shown in window titles, the top bar, message boxes and backup file names.</summary>
    public const string Name = "EquipLink";

    /// <summary>Folder under %LOCALAPPDATA% that holds settings.json, logs and the extracted PuTTY.</summary>
    public const string DataFolder = "EquipLink";
}
