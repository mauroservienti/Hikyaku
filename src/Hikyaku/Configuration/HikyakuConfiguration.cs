using Microsoft.Extensions.Options;

namespace Hikyaku.Configuration;

static class HikyakuConfiguration
{
    public static IConfigurationBuilder AddHikyakuEnvironmentVariables(this IConfigurationBuilder builder) =>
        builder.Add(new HikyakuEnvironmentVariablesSource());

    /// <summary>
    /// Binds and validates the settings eagerly: the NServiceBus endpoint is configured before the host starts,
    /// so invalid settings must fail here rather than at first use.
    /// </summary>
    public static HikyakuSettings AddHikyakuSettings(this IHostApplicationBuilder builder)
    {
        var settings = Load(builder.Configuration);

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(Options.Create(settings));

        return settings;
    }

    public static HikyakuSettings Load(IConfiguration configuration)
    {
        var settings = configuration.GetSection(HikyakuSettings.SectionName).Get<HikyakuSettings>() ?? new HikyakuSettings();

        var result = new HikyakuSettingsValidator().Validate(null, settings);
        if (result.Failed)
        {
            throw new OptionsValidationException(HikyakuSettings.SectionName, typeof(HikyakuSettings), result.Failures);
        }

        return settings;
    }
}
