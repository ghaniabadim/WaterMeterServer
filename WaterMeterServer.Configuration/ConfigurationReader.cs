using Microsoft.Extensions.Configuration;

namespace WaterMeterServer.Configuration;

public static class ConfigurationReader
{
    /// <summary>Binds a configuration section while preserving option type defaults when keys are absent.</summary>
    public static TOptions ReadSection<TOptions>(IConfiguration configuration, string sectionName)
        where TOptions : class, new() =>
        configuration.GetSection(sectionName).Get<TOptions>() ?? new TOptions();
}
