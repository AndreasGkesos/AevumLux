using AevumLux.Core.Services.Implementations;
using AevumLux.Core.Services.Interfaces;

namespace AevumLux.Tests;

public sealed class AppSettingsServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aevumlux-settings-" + Guid.NewGuid());

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void Theme_defaults_to_the_windows_setting()
    {
        Assert.Equal(AppTheme.System, new AppSettingsService(_folder).Theme);
    }

    [Fact]
    public void Theme_is_saved_and_reported_when_it_changes()
    {
        var settings = new AppSettingsService(_folder);
        AppTheme? reported = null;
        settings.ThemeChanged += (_, theme) => reported = theme;

        settings.Theme = AppTheme.Dark;

        Assert.Equal(AppTheme.Dark, reported);
        Assert.Equal(AppTheme.Dark, new AppSettingsService(_folder).Theme);
    }
}
