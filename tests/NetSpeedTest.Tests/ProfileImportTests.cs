using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Models;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class ProfileImportTests
{
    [Theory]
    [InlineData(".bin")]
    [InlineData(".json")]
    public void Hbcs_round_trip_preserves_order_data_and_filters_urls_before_saving(string extension)
    {
        using var ctx = new WebApiTestContext();
        var file = Path.Combine(ctx.Temp.Path, "配置" + extension);
        var profiles = new List<SpeedTestProfile>
        {
            new() { Name = "配置 A", DownloadUrls = ["https://d.example/a", "https://skip.example/"], UploadUrls = ["https://u.example/a"] },
            new() { Name = "配置 B", DownloadUrls = ["https://d.example/b", "https://d.example/c"] }
        };
        ctx.Profiles.ExportToFile(profiles, file);
        var parsed = JsonSerializer.Deserialize<HbcsConfigFile>(File.ReadAllText(file))!;
        Assert.Equal("HBCS_SPEED_TEST_CONFIG", parsed.Format);
        Assert.Equal(1, parsed.Version);
        Assert.Equal(new[] { 1, 2 }, parsed.Profiles.Select(p => p.Id));
        int changes = 0;
        ctx.Profiles.ProfilesChanged += () => changes++;
        var imported = ctx.Profiles.ImportFromFile(file, url => url.Contains("skip.example"));
        Assert.Equal(1, changes);
        Assert.Equal(profiles.Select(p => p.Name), imported.Select(p => p.Name));
        Assert.Equal(new[] { "https://d.example/a" }, imported[0].DownloadUrls);
        Assert.Equal(profiles[0].UploadUrls, imported[0].UploadUrls);
        Assert.Equal(profiles[1].DownloadUrls, imported[1].DownloadUrls);
        var saved = ctx.Profiles.GetAllProfiles();
        Assert.Equal(3, saved.Count);
        foreach (var profile in imported)
        {
            Assert.DoesNotContain(profiles, p => p.Id == profile.Id);
            var row = Assert.Single(saved, p => p.Id == profile.Id);
            Assert.Equal(profile.Name, row.Name);
            Assert.Equal(profile.DownloadUrls, row.DownloadUrls);
            Assert.Equal(profile.UploadUrls, row.UploadUrls);
        }
    }

    [Fact]
    public void Failed_second_insert_rolls_back_the_entire_import_without_notifying()
    {
        using var ctx = new WebApiTestContext();
        var file = Path.Combine(ctx.Temp.Path, "profiles.bin");
        ctx.Profiles.ExportToFile([new() { Name = "first" }, new() { Name = "second" }], file);
        var original = Assert.Single(ctx.Profiles.GetAllProfiles());
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(ctx.Temp.Path, "api.db"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER fail_second BEFORE INSERT ON SpeedTestProfiles WHEN NEW.Name = 'second'
            BEGIN SELECT RAISE(ABORT, 'second failed'); END;
            """;
        command.ExecuteNonQuery();
        var changes = 0;
        ctx.Profiles.ProfilesChanged += () => changes++;
        Assert.Throws<SqliteException>(() => ctx.Profiles.ImportFromFile(file));
        Assert.Equal(0, changes);
        Assert.Equal(original.Id, Assert.Single(ctx.Profiles.GetAllProfiles()).Id);
        command.CommandText = "DROP TRIGGER fail_second";
        command.ExecuteNonQuery();
        Assert.Equal(2, ctx.Profiles.ImportFromFile(file).Count);
        Assert.Equal(3, ctx.Profiles.GetAllProfiles().Count);
        Assert.Equal(1, changes);
    }

    [Theory]
    [InlineData("""{"profiles":[null]}""")]
    [InlineData("""{"profiles":[]}""")]
    [InlineData("""{"format":"OTHER","profiles":[{"name":"other"}]}""")]
    [InlineData("""{"profiles":null}""")]
    public void Empty_or_mismatched_file_cannot_report_a_successful_import(string content)
    {
        using var ctx = new WebApiTestContext();
        var file = Path.Combine(ctx.Temp.Path, "invalid.json");
        File.WriteAllText(file, content);
        var changes = 0;
        ctx.Profiles.ProfilesChanged += () => changes++;
        Assert.Throws<InvalidDataException>(() => ctx.Profiles.ImportFromFile(file));
        Assert.Single(ctx.Profiles.GetAllProfiles());
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Invalid_json_cannot_prevent_later_import_of_a_legacy_file_without_metadata()
    {
        using var ctx = new WebApiTestContext();
        var file = Path.Combine(ctx.Temp.Path, "legacy.json");
        File.WriteAllText(file, "{");
        Assert.Throws<JsonException>(() => ctx.Profiles.ImportFromFile(file));
        Assert.Single(ctx.Profiles.GetAllProfiles());
        File.WriteAllText(file, """
            {"profiles":[{"name":"","downloadUrls":[null," "," https://d.example "],"uploadUrls":null}]}
            """);
        var row = Assert.Single(ctx.Profiles.ImportFromFile(file));
        Assert.Equal("导入配置", row.Name);
        Assert.Equal(new[] { "https://d.example" }, row.DownloadUrls);
        Assert.Empty(row.UploadUrls);
    }

    [Fact]
    public void Updating_a_profile_keeps_its_original_creation_time()
    {
        using var ctx = new WebApiTestContext();
        var row = Assert.Single(ctx.Profiles.GetAllProfiles());
        var original = row.CreatedAt;
        row.CreatedAt = original.AddMonths(-1);
        row.Name = "改名";
        ctx.Profiles.SaveProfile(row);
        var saved = Assert.Single(ctx.Profiles.GetAllProfiles());
        Assert.Equal(original, saved.CreatedAt);
        Assert.Equal(row.Name, saved.Name);
    }
}
