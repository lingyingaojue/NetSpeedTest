using System.Text.Json;
using NetSpeedTest.Models;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class ProfileServiceTests
{
    private static Task<int> Delete(WebApiTestContext ctx, string id) => Send(ctx, JsonSerializer.Serialize(new { id, delete = true }));
    private static async Task<int> Send(WebApiTestContext ctx, string json) =>
        (await ctx.DispatchAsync("POST", "/api/profiles", json)).Status;

    [Fact]
    public async Task Deleting_the_last_profile_is_rejected_across_both_entry_points()
    {
        using var ctx = new WebApiTestContext();
        var original = Assert.Single(ctx.Profiles.GetAllProfiles());
        var events = 0;
        ctx.Profiles.ProfilesChanged += () => events++;
        Assert.Equal(400, await Delete(ctx, original.Id));
        Assert.Throws<InvalidOperationException>(() => ctx.Profiles.DeleteProfile(original.Id));
        Assert.Equal(0, events);
        Assert.Equal(original.Id, Assert.Single(ctx.Profiles.GetAllProfiles()).Id);
        Assert.Equal(200, await Send(ctx, """{"name":"new","id":"one"}"""));
        Assert.Equal(200, await Delete(ctx, original.Id));
        Assert.Equal("one", Assert.Single(ctx.Profiles.GetAllProfiles()).Id);
        Assert.Equal(2, events);
        Assert.Equal(400, await Send(ctx, """{"delete":true}"""));
        Assert.Equal(2, events);
    }

    [Fact]
    public async Task Concurrent_deletion_keeps_exactly_one_profile()
    {
        using var ctx = new WebApiTestContext();
        ctx.Profiles.SaveProfile(new SpeedTestProfile { Name = "second" });
        var profiles = ctx.Profiles.GetAllProfiles();
        var responses = await Task.WhenAll(profiles.Select(p => Task.Run(() => Delete(ctx, p.Id))));
        Assert.Equal(new[] { 200, 400 }, responses.Order());
        Assert.Single(ctx.Profiles.GetAllProfiles());
    }
}
