using System.Data;
using System.Net;
using System.Text.Json;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Data.SqlClient;

namespace BonDemo.Services;

/// <summary>What the browser sends when someone turns notifications on.</summary>
public record PushDevice(string? Endpoint, string? P256dh, string? Auth);

/// <summary>Sends Web Push notifications to the devices saved in dbo.PushSubscriptions.</summary>
public class PushNotifier(Database database, IConfiguration configuration, ILogger<PushNotifier> logger)
{
    // The site sends requests to these addresses, so only the browsers' own push services are allowed.
    private static readonly string[] PushServices =
        ["googleapis.com", "google.com", "push.services.mozilla.com", "notify.windows.com", "push.apple.com"];

    // A device that registered seconds ago can be unknown to Google for a moment, so try again before removing it.
    private static readonly TimeSpan[] Attempts =
        [TimeSpan.Zero, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15)];

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Null until the keys are set, which turns notifications off.</summary>
    public string? PublicKey { get; } =
        string.IsNullOrEmpty(configuration["WebPush:PrivateKey"]) ? null : configuration["WebPush:PublicKey"];

    /// <returns>False when the address isn't a real push service.</returns>
    public async Task<bool> SaveAsync(string userId, PushDevice device)
    {
        if (device is not { Endpoint.Length: > 0 and <= 1000, P256dh.Length: > 0 and <= 100, Auth.Length: > 0 and <= 50 }
            || !Uri.TryCreate(device.Endpoint, UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps
            || !PushServices.Any(host => address.Host == host || address.Host.EndsWith("." + host)))
            return false;

        // A browser has one address, so it moves to whoever is signed in on it now.
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand("""
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            UPDATE dbo.PushSubscriptions WITH (UPDLOCK, SERIALIZABLE)
            SET UserId = @UserId, P256dh = @P256dh, Auth = @Auth
            WHERE Endpoint = @Endpoint;
            IF @@ROWCOUNT = 0
                INSERT INTO dbo.PushSubscriptions (UserId, Endpoint, P256dh, Auth)
                VALUES (@UserId, @Endpoint, @P256dh, @Auth);
            COMMIT;
            """, connection);
        command.Parameters.Add("@UserId", SqlDbType.NVarChar, 450).Value = userId;
        command.Parameters.Add("@Endpoint", SqlDbType.VarChar, 1000).Value = device.Endpoint;
        command.Parameters.Add("@P256dh", SqlDbType.VarChar, 100).Value = device.P256dh;
        command.Parameters.Add("@Auth", SqlDbType.VarChar, 50).Value = device.Auth;
        await command.ExecuteNonQueryAsync();
        return true;
    }

    public void NotifyAdmins(string title, string body, string url) => Send("""
        SELECT s.Endpoint, s.P256dh, s.Auth
        FROM dbo.PushSubscriptions s
        JOIN dbo.AspNetUserRoles ur ON ur.UserId = s.UserId
        JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
        WHERE r.Name = N'Admin'
        """, null, title, body, url);

    public void NotifyUser(string userId, string title, string body, string url) => Send(
        "SELECT Endpoint, P256dh, Auth FROM dbo.PushSubscriptions WHERE UserId = @UserId", userId, title, body, url);

    /// <summary>Sends in the background, so a slow or failed notification never holds up a payment.</summary>
    private void Send(string sql, string? userId, string title, string body, string url)
    {
        if (PublicKey is null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var message = JsonSerializer.Serialize(new { title, body, url });
                var devices = await ReadDevicesAsync(sql, userId);
                await Task.WhenAll(devices.Select(device => SendAsync(device, message)));
            }
            catch (Exception error)
            {
                logger.LogError(error, "Could not send notifications.");
            }
        });
    }

    private async Task<List<PushSubscription>> ReadDevicesAsync(string sql, string? userId)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        if (userId is not null) command.Parameters.Add("@UserId", SqlDbType.NVarChar, 450).Value = userId;
        await using var reader = await command.ExecuteReaderAsync();

        var devices = new List<PushSubscription>();
        while (await reader.ReadAsync())
        {
            var device = new PushSubscription { Endpoint = reader.GetString(0) };
            device.SetKey(PushEncryptionKeyName.P256DH, reader.GetString(1));
            device.SetKey(PushEncryptionKeyName.Auth, reader.GetString(2));
            devices.Add(device);
        }
        return devices;
    }

    private async Task SendAsync(PushSubscription device, string message)
    {
        foreach (var delay in Attempts)
        {
            await Task.Delay(delay);
            try
            {
                using var authentication = new VapidAuthentication(PublicKey!, configuration["WebPush:PrivateKey"]!)
                {
                    Subject = configuration["WebPush:Subject"]
                };
                await new PushServiceClient(http).RequestPushMessageDeliveryAsync(
                    device, new PushMessage(message) { Urgency = PushMessageUrgency.High }, authentication);
                return;
            }
            catch (PushServiceClientException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                logger.LogInformation("The push service doesn't know this device ({Status}).", (int)error.StatusCode);
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "A notification was not delivered.");
                return;
            }
        }

        // Still unknown: the person turned notifications off or removed the browser.
        try
        {
            await using var connection = await database.OpenAsync();
            await using var command = new SqlCommand("DELETE FROM dbo.PushSubscriptions WHERE Endpoint = @Endpoint", connection);
            command.Parameters.Add("@Endpoint", SqlDbType.VarChar, 1000).Value = device.Endpoint;
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException error)
        {
            logger.LogWarning(error, "Could not remove a device.");
        }
    }
}
