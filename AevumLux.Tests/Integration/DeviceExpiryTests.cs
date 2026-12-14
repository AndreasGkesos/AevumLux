using System.Net;

namespace AevumLux.Tests.Integration;

/// <summary>
/// The one test that has to wait for the clock. It has its own test server, which puts it in a collection
/// of its own, so it runs at the same time as all the others instead of after them.
/// </summary>
[Collection(DeviceExpiryCollection.Name)]
public class DeviceExpiryTests(TestIdp idp)
{
    [Fact(Timeout = 60000)]
    public async Task The_expired_code_scenario_stops_working_after_twenty_seconds()
    {
        using var client = new IdpClient(idp.BaseUrl);
        var (status, started) = await client.PostFormAsync("/connect/device", ("client_id", "dc-expired"), ("scope", "api"));
        Assert.Equal(HttpStatusCode.OK, status);

        await Task.Delay(TimeSpan.FromSeconds(22));
        var (_, body) = await client.PostFormAsync("/connect/token",
            ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), ("client_id", "dc-expired"),
            ("device_code", started.GetProperty("device_code").GetString()!));

        Assert.Equal("expired_token", IdpClient.Error(body));
    }
}

[CollectionDefinition(Name)]
public sealed class DeviceExpiryCollection : ICollectionFixture<TestIdp>
{
    public const string Name = "Test identity server for the device expiry";
}
