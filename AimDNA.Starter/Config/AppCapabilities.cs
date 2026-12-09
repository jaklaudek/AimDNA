namespace AimDNA.Starter;

/// <summary>Build-time capabilities (e.g. friend logger-only distribution).</summary>
internal static class AppCapabilities
{
#if LOGGER_ONLY
    public static bool LoggerOnly => true;
#else
    public static bool LoggerOnly => false;
#endif
}
