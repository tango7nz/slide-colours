using SlideColours.Models;

namespace SlideColours.Tests;

public class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SlideColoursTests-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public AppSettingsTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "settings.json");
        AppSettings.OverridePath = _path;
    }

    public void Dispose()
    {
        AppSettings.OverridePath = null;
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp files can linger */ }
    }

    [Fact]
    public void MigrateRig_RepairsDuplicateIdsAndClampsUniverse()
    {
        var settings = new AppSettings
        {
            RigInitialised = true,
            Protocol = "sacn",
            Universe = 70000,
            Fixtures =
            {
                new Fixture { Id = "same", Name = "A", StartChannel = 1 },
                new Fixture { Id = "same", Name = "B", StartChannel = 4 },
            },
            Groups =
            {
                new LightGroup { Id = "g", Name = "Wash", FixtureIds = { "same" } },
            },
        };

        settings.MigrateRig();

        Assert.Equal(2, settings.Fixtures.Select(f => f.Id).Distinct().Count());
        Assert.Equal("same", settings.Fixtures[0].Id);
        Assert.NotEqual("same", settings.Fixtures[1].Id);
        Assert.Equal(63999, settings.Universe);
        Assert.Contains("same", settings.Groups[0].FixtureIds);
    }

    [Fact]
    public void Save_WritesAtomicallyAndKeepsThePreviousFile()
    {
        var first = new AppSettings { RigInitialised = true, FadeMs = 100 };
        first.MigrateRig();
        Assert.True(first.Save());

        var second = AppSettings.Load();
        second.FadeMs = 250;
        Assert.True(second.Save());

        Assert.True(File.Exists(_path));
        Assert.True(File.Exists(_path + ".bak"));
        Assert.Contains("\"FadeMs\": 100", File.ReadAllText(_path + ".bak"));
        Assert.Contains("\"FadeMs\": 250", File.ReadAllText(_path));
        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public void Load_RestoresTheBackupWhenTheMainFileIsCorrupt()
    {
        var settings = new AppSettings { RigInitialised = true, FadeMs = 333 };
        settings.MigrateRig();
        Assert.True(settings.Save());
        settings.FadeMs = 444;
        Assert.True(settings.Save());

        File.WriteAllText(_path, "{ this is not json");

        var loaded = AppSettings.Load();

        Assert.Equal(333, loaded.FadeMs);
        Assert.Contains("previous copy", AppSettings.LoadProblem);
        Assert.True(File.Exists(_path + ".corrupt"));
    }

    [Fact]
    public void Load_FallsBackToDefaultsWhenThereIsNoBackup()
    {
        File.WriteAllText(_path, "not settings");

        var loaded = AppSettings.Load();

        Assert.True(loaded.RigInitialised);
        Assert.Contains("default settings", AppSettings.LoadProblem);
        Assert.True(File.Exists(_path + ".corrupt"));
    }

    [Fact]
    public void ClampUniverse_UsesTheProtocolRange()
    {
        Assert.Equal(0, AppSettings.ClampUniverse("artnet", -3));
        Assert.Equal(32767, AppSettings.ClampUniverse("artnet", 40000));
        Assert.Equal(1, AppSettings.ClampUniverse("sacn", 0));
        Assert.Equal(63999, AppSettings.ClampUniverse("sacn", 70000));
    }
}
