namespace DeskPane.Services;

public static class StartupServiceFactory
{
    public static IStartupService Create(AppDistributionService distribution, SettingsService? settingsService = null)
    {
        return new DirectStartupService(settingsService);
    }
}
