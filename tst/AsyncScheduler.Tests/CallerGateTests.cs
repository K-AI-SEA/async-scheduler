using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AsyncScheduler.Tests;

[Collection("scheduler")]
public class CallerGateTests : IAsyncLifetime
{
    private const string KeyA = "key-a-0123456789abcdef";
    private const string KeyB = "key-b-0123456789abcdef";
    private Receiver receiver = null!;
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient client = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        receiver = await Receiver.StartAsync();
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Callers:0:Name", "a");
            b.UseSetting("Callers:0:Key", KeyA);
            b.UseSetting("Callers:0:Destinations:0", receiver.BaseUrl + "/a/");
            b.UseSetting("Callers:1:Name", "b");
            b.UseSetting("Callers:1:Key", KeyB);
            b.UseSetting("Callers:1:Destinations:0", receiver.BaseUrl + "/b/");
        });
        client = factory.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await factory.DisposeAsync();
        await receiver.DisposeAsync();
    }

    private string Dest(string path) => Uri.EscapeDataString(receiver.BaseUrl + path);

    [Fact]
    public async Task A_caller_registers_and_fires_to_its_own_destination_with_its_headers()
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/c/{KeyA}/v1/jobs/http/recurring?name=t&id=own&cron=*/2%20*%20*%20*%20*%20*&destinationUrl={Dest("/a/job")}");
        req.Headers.Add("X-Trace", "own-1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(req, Ct)).StatusCode);

        Assert.True(await Receiver.WaitFor(() => receiver.To("/a/job").Any(), TimeSpan.FromSeconds(15)));
        var call = receiver.To("/a/job").First();
        Assert.Equal("own-1", call.Headers["X-Trace"]);
        Assert.DoesNotContain(call.Headers.Values, v => v.Contains(KeyA));
        await client.DeleteAsync($"/c/{KeyA}/v1/jobs/recurring/t-own", Ct);
    }

    [Theory]
    [InlineData("recurring", "&cron=*%20*%20*%20*%20*")]
    [InlineData("enqueue", "")]
    [InlineData("schedule", "&scheduledTime=2030-01-01T00:00:00Z")]
    public async Task Another_callers_destination_is_refused_at_registration(string route, string extra)
    {
        var resp = await client.PostAsync($"/c/{KeyA}/v1/jobs/http/{route}?destinationUrl={Dest("/b/job")}{extra}", null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Contains("not allowed for caller 'a'", await resp.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_prefix_must_end_on_a_path_segment_and_match_the_host()
    {
        var sibling = await client.PostAsync($"/c/{KeyA}/v1/jobs/http/enqueue?destinationUrl={Dest("/ab/job")}", null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, sibling.StatusCode);
        var other = await client.PostAsync($"/c/{KeyA}/v1/jobs/http/enqueue?destinationUrl={Uri.EscapeDataString("http://elsewhere:1/a/job")}", null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
    }

    [Fact]
    public async Task No_key_or_an_unknown_key_is_refused()
    {
        var none = await client.PostAsync($"/v1/jobs/http/enqueue?destinationUrl={Dest("/a/job")}", null, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        var wrong = await client.PostAsync($"/c/not-a-key-0123456789/v1/jobs/http/enqueue?destinationUrl={Dest("/a/job")}", null, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Ct)).StatusCode);
    }

    [Fact]
    public void A_short_key_fails_startup()
    {
        using var bad = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Callers:0:Name", "x");
            b.UseSetting("Callers:0:Key", "short");
            b.UseSetting("Callers:0:Destinations:0", "http://x/");
        });
        Assert.ThrowsAny<Exception>(() => bad.CreateClient());
    }
}
