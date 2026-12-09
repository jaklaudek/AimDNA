namespace AimDNA.Ingest;

/// <summary>
/// The one place that defines the product name shown to the user (web page title and header, tray, window titles,
/// balloon notifications). Internal identifiers (namespaces, data folder, pipe and mutex names) deliberately stay as they are,
/// so renaming the product never orphans existing data.
/// </summary>
public static class AppBranding
{
    public const string Name = "AimDNA";
}
