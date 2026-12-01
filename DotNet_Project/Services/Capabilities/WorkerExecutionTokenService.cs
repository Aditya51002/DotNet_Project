using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNet_Project.Configuration;
using Microsoft.Extensions.Options;

namespace DotNet_Project.Services.Capabilities;

public sealed record WorkerExecutionGrant(
    string UserId,
    string Role,
    string ConversationId,
    int? ChildProfileId,
    List<int> AuthorizedChildIds,
    long ExpiresAtUnix);

public interface IWorkerExecutionTokenService
{
    string IssueToken(string userId, string role, string conversationId, int? childProfileId, IReadOnlyList<int> authorizedChildIds);
    WorkerExecutionGrant? ValidateToken(string? token);
}

/// <summary>
/// Issues short-lived HMAC-SHA256 signed grants for authenticated text/voice turns
/// so ASP.NET capability discovery and execution endpoints can authorize service callbacks
/// without trusting client-supplied IDs and without requiring a VoiceSession for text turns.
/// </summary>
public sealed class WorkerExecutionTokenService(
    IOptions<LiveKitOptions> liveKitOptions,
    IConfiguration configuration) : IWorkerExecutionTokenService
{
    private static readonly TimeSpan TokenTtl = TimeSpan.FromMinutes(10);
    private static readonly string ProcessEphemeralSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public string IssueToken(
        string userId,
        string role,
        string conversationId,
        int? childProfileId,
        IReadOnlyList<int> authorizedChildIds)
    {
        var grant = new WorkerExecutionGrant(
            userId,
            role,
            conversationId,
            childProfileId,
            authorizedChildIds.ToList(),
            DateTimeOffset.UtcNow.Add(TokenTtl).ToUnixTimeSeconds());

        var payloadJson = JsonSerializer.SerializeToUtf8Bytes(grant);
        var payloadB64 = Base64UrlEncode(payloadJson);
        var sigB64 = Sign(payloadB64);
        return $"{payloadB64}.{sigB64}";
    }

    public WorkerExecutionGrant? ValidateToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var dot = token.IndexOf('.');
        if (dot <= 0 || dot >= token.Length - 1) return null;

        var payloadB64 = token[..dot];
        var sigB64 = token[(dot + 1)..];
        var expectedSig = Sign(payloadB64);

        var sigBytes = Encoding.UTF8.GetBytes(sigB64);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedSig);
        if (sigBytes.Length != expectedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(sigBytes, expectedBytes))
        {
            return null;
        }

        try
        {
            var payloadBytes = Base64UrlDecode(payloadB64);
            var grant = JsonSerializer.Deserialize<WorkerExecutionGrant>(payloadBytes);
            if (grant is null ||
                string.IsNullOrWhiteSpace(grant.UserId) ||
                string.IsNullOrWhiteSpace(grant.Role) ||
                grant.ExpiresAtUnix < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                return null;
            }
            return grant;
        }
        catch
        {
            return null;
        }
    }

    private string Sign(string payloadB64)
    {
        var secret = !string.IsNullOrWhiteSpace(liveKitOptions.Value.ServiceToken)
            ? liveKitOptions.Value.ServiceToken
            : (!string.IsNullOrWhiteSpace(configuration["MINDCARE_SERVICE_TOKEN"])
                ? configuration["MINDCARE_SERVICE_TOKEN"]!
                : ProcessEphemeralSecret);

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes($"mindcare-exec:{secret}"));
        var mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(payloadB64));
        return Base64UrlEncode(mac);
    }

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        var padded = input.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}
