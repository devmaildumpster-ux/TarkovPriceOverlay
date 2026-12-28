using System.Net;
using System.Text;
using TarkovOverlay.Core.Settings;
using TarkovOverlay.Core.Updates;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>1.8.4: Stable / Beta release channels.</summary>
public class ReleaseChannelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tpo-chan-" + Guid.NewGuid().ToString("N"));
    private string Cache => Path.Combine(_dir, "update-check.json");
    public ReleaseChannelTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class Fake : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond = _ => new(HttpStatusCode.OK);
        public readonly List<Uri> Urls = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Urls.Add(r.RequestUri!);
            return Task.FromResult(Respond(r));
        }
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Rel(string tag, bool draft = false, bool pre = false, string assets = "") =>
        $"{{\"tag_name\":\"{tag}\",\"html_url\":\"https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases/tag/{tag}\",\"draft\":{(draft ? "true" : "false")},\"prerelease\":{(pre ? "true" : "false")},\"assets\":[{assets}]}}";

    /// <summary>Mixed list: stable 1.8.4 is latest stable, 1.9.0-beta.2 is the newest prerelease, plus a draft and junk.</summary>
    private static string MixedList() => "[" + string.Join(",",
        Rel("v1.9.0-beta.2", pre: true),
        Rel("v1.9.0-beta.3", draft: true, pre: true),
        Rel("v1.9.0-beta.1", pre: true),
        Rel("v1.8.4"),
        Rel("nightly-build"),
        Rel("v1.8.3")) + "]";

    private static AppVersion V(string? s) { Assert.True(AppVersion.TryParse(s, out var v)); return v; }

    [Theory]
    [InlineData("1.9.0-beta.1", "1.9.0-beta.2")]
    [InlineData("1.9.0-beta.2", "1.9.0")]
    [InlineData("1.9.0-beta.1", "1.9.0")]
    [InlineData("1.8.4", "1.9.0-beta.1")]
    [InlineData("1.8.4", "1.8.5-beta.1")]
    [InlineData("v1.9.0-beta.9", "v1.9.0-beta.10")]
    public void Prerelease_Versions_Order_Like_SemVer(string lo, string hi)
    {
        Assert.True(V(lo) < V(hi));
        Assert.True(V(hi) > V(lo));
    }

    [Fact]
    public void Prerelease_Tag_Parses_And_Prints_With_Suffix()
    {
        var v = V("v1.9.0-beta.1");
        Assert.True(v.IsPrerelease);
        Assert.Equal("1.9.0-beta.1", v.ToString());
        Assert.Equal("1.9.0-beta.1", V("1.9.0-beta.1+abc123").ToString());
        Assert.False(V("1.9.0").IsPrerelease);
    }

    [Fact]
    public void Update_Zip_Name_Keeps_The_Prerelease_Suffix()
    {
        Assert.Equal("TarkovPriceOverlay-update-1.8.4.zip", UpdatePackage.UpdateZipName(V("1.8.4")));
        Assert.Equal("TarkovPriceOverlay-update-1.9.0-beta.1.zip", UpdatePackage.UpdateZipName(V("v1.9.0-beta.1")));
    }

    [Fact]
    public void Update_Asset_Selection_Finds_A_Prerelease_Update_Zip()
    {
        var json = Rel("v1.9.0-beta.1", pre: true, assets:
            "{\"name\":\"TarkovPriceOverlay-update-1.9.0-beta.1.zip\",\"size\":10,\"browser_download_url\":\"https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases/download/v1.9.0-beta.1/TarkovPriceOverlay-update-1.9.0-beta.1.zip\"}," +
            "{\"name\":\"TarkovPriceOverlay-win-x64.zip\",\"size\":10,\"browser_download_url\":\"https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases/download/v1.9.0-beta.1/TarkovPriceOverlay-win-x64.zip\"}");
        var rel = ReleaseInfo.Parse(json);
        var choice = UpdatePackage.SelectAsset(rel, InstallKind.SelfContained);
        Assert.NotNull(choice);
        Assert.Equal("TarkovPriceOverlay-update-1.9.0-beta.1.zip", choice!.Asset.Name);
    }

    [Fact]
    public void Channel_Setting_Defaults_To_Stable_And_Normalizes()
    {
        Assert.Equal("stable", new AppSettings().ReleaseChannel);
        Assert.Equal("stable", ReleaseChannels.Normalize(null));
        Assert.Equal("stable", ReleaseChannels.Normalize("nightly"));
        Assert.Equal("beta", ReleaseChannels.Normalize(" Beta "));
    }

    [Fact]
    public void Pick_Stable_Skips_Prereleases_And_Drafts_Beta_Takes_Newest()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(MixedList());
        var list = doc.RootElement.EnumerateArray().Select(ReleaseInfo.Parse).ToList();
        Assert.Equal("1.8.4", V(UpdateChecker.PickRelease(list, "stable")!.Tag).ToString());
        Assert.Equal("1.9.0-beta.2", V(UpdateChecker.PickRelease(list, "beta")!.Tag).ToString());
    }


    [Fact]
    public void Stable_Channel_Offers_Newer_Or_Rollback_From_Prerelease_Only()
    {
        Assert.True(UpdateChecker.IsOffered(V("1.8.3"), V("1.8.4"), "stable"));
        Assert.False(UpdateChecker.IsOffered(V("1.8.4"), V("1.8.4"), "stable"));
        Assert.False(UpdateChecker.IsOffered(V("1.8.4"), V("1.9.0-beta.1"), "stable"));
        // on 1.9.0-beta.1, switching to Stable offers 1.8.4 (rollback)
        Assert.True(UpdateChecker.IsOffered(V("1.9.0-beta.1"), V("1.8.4"), "stable"));
        // a stable build is never rolled back to an older stable
        Assert.False(UpdateChecker.IsOffered(V("1.8.4"), V("1.8.3"), "stable"));
        // beta offers anything newer, never older
        Assert.True(UpdateChecker.IsOffered(V("1.8.4"), V("1.9.0-beta.1"), "beta"));
        Assert.True(UpdateChecker.IsOffered(V("1.9.0-beta.1"), V("1.9.0-beta.2"), "beta"));
        Assert.False(UpdateChecker.IsOffered(V("1.9.0"), V("1.9.0-beta.2"), "beta"));
    }

    [Fact]
    public async Task Beta_Check_Reads_The_Release_List_And_Offers_The_Newest_Prerelease()
    {
        var gh = new Fake { Respond = _ => Json(MixedList()) };
        var c = new UpdateChecker(Cache, gh);
        var r = await c.CheckAsync(true, null, current: V("1.8.4"), channel: "beta");
        Assert.Equal(UpdateStatus.Available, r.Status);
        Assert.Equal("1.9.0-beta.2", r.Latest!.Value.ToString());
        Assert.Contains("/releases", gh.Urls.Single().AbsolutePath);
        Assert.DoesNotContain("/releases/latest", gh.Urls.Single().AbsolutePath);
    }

    [Fact]
    public async Task Stable_Check_Uses_Releases_Latest_And_Offers_Rollback_For_A_Prerelease_Build()
    {
        var gh = new Fake { Respond = _ => Json(Rel("v1.8.4")) };
        var c = new UpdateChecker(Cache, gh);
        var r = await c.CheckAsync(true, null, current: V("1.9.0-beta.1"), channel: "stable");
        Assert.Equal(UpdateStatus.Available, r.Status);
        Assert.Equal("1.8.4", r.Latest!.Value.ToString());
        Assert.EndsWith("/releases/latest", gh.Urls.Single().AbsolutePath);

        var same = await new UpdateChecker(null, gh).CheckAsync(true, null, current: V("1.8.4"), channel: "stable");
        Assert.Equal(UpdateStatus.UpToDate, same.Status);
    }

    [Fact]
    public async Task Cached_Result_From_The_Other_Channel_Is_Not_Reused()
    {
        var gh = new Fake { Respond = req => req.RequestUri!.AbsolutePath.EndsWith("/latest") ? Json(Rel("v1.8.4")) : Json(MixedList()) };
        var stable = await new UpdateChecker(Cache, gh).CheckAsync(true, null, current: V("1.8.3"), channel: "stable");
        Assert.Equal("1.8.4", stable.Latest!.Value.ToString());
        var beta = await new UpdateChecker(Cache, gh).CheckAsync(true, null, current: V("1.8.3"), channel: "beta");
        Assert.False(beta.FromCache);
        Assert.Equal("1.9.0-beta.2", beta.Latest!.Value.ToString());
        var again = await new UpdateChecker(Cache, gh).CheckAsync(true, null, current: V("1.8.3"), channel: "beta");
        Assert.True(again.FromCache);
        Assert.Equal("1.9.0-beta.2", again.Latest!.Value.ToString());
    }

    [Fact]
    public async Task Fetch_For_Beta_Returns_The_Prerelease_With_Its_Assets()
    {
        var gh = new Fake { Respond = _ => Json(MixedList()) };
        var rel = await new UpdateChecker(null, gh).FetchLatestAsync("beta");
        Assert.Equal("v1.9.0-beta.2", rel.Tag);
        Assert.True(rel.Prerelease);
    }
}
