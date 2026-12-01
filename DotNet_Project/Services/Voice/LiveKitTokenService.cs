using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNet_Project.Configuration;
using Microsoft.Extensions.Options;

namespace DotNet_Project.Services.Voice;

public sealed class LiveKitConfigurationException(IReadOnlyList<string> missingKeys)
    : InvalidOperationException($"LiveKit configuration is missing: {string.Join(", ", missingKeys)}.")
{
    public IReadOnlyList<string> MissingKeys { get; } = missingKeys;
}

public interface ILiveKitTokenService
{
    (string Token, DateTime ExpiresAt, string LiveKitUrl) GenerateParticipantToken(
        string sessionId,
        string roomName,
        string participantIdentity,
        string voiceMode,
        string userId,
        int? childProfileId,
        string? conversationId = null);
}

public class LiveKitTokenService(
    IOptions<LiveKitOptions> options,
    IConfiguration configuration) : ILiveKitTokenService
{
    public (string Token, DateTime ExpiresAt, string LiveKitUrl) GenerateParticipantToken(
        string sessionId,
        string roomName,
        string participantIdentity,
        string voiceMode,
        string userId,
        int? childProfileId,
        string? conversationId = null)
    {
        var opts = options.Value;
        var url = FirstNonEmpty(opts.Url, configuration["LIVEKIT_URL"]);
        var apiKey = FirstNonEmpty(opts.ApiKey, configuration["LIVEKIT_API_KEY"]);
        var apiSecret = FirstNonEmpty(opts.ApiSecret, configuration["LIVEKIT_API_SECRET"]);

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(url)) missing.Add("LIVEKIT_URL");
        if (string.IsNullOrWhiteSpace(apiKey)) missing.Add("LIVEKIT_API_KEY");
        if (string.IsNullOrWhiteSpace(apiSecret)) missing.Add("LIVEKIT_API_SECRET");
        if (missing.Count > 0)
        {
            throw new LiveKitConfigurationException(missing);
        }

        var ttlMinutes = Math.Clamp(opts.TokenTtlMinutes <= 0 ? 10 : opts.TokenTtlMinutes, 1, 30);
        var now = DateTimeOffset.UtcNow;
        var exp = now.AddMinutes(ttlMinutes);
        var pythonMode = voiceMode == "ParentBuddy" ? "parent_buddy" : "child_buddy";

        var header = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            alg = "HS256",
            typ = "JWT"
        }));

        var dispatchMeta = JsonSerializer.Serialize(new
        {
            mode = pythonMode,
            session_id = sessionId,
            conversation_id = string.IsNullOrWhiteSpace(conversationId) ? null : conversationId.Trim(),
            user_id = userId,
            child_profile_id = childProfileId
        });

        var payloadObj = new Dictionary<string, object?>
        {
            ["iss"] = apiKey,
            ["sub"] = participantIdentity,
            ["nbf"] = now.ToUnixTimeSeconds(),
            ["exp"] = exp.ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["video"] = new Dictionary<string, object>
            {
                ["roomJoin"] = true,
                ["room"] = roomName,
                ["canPublish"] = true,
                ["canSubscribe"] = true,
                ["canPublishSources"] = new[] { "microphone" },
                ["roomAdmin"] = false,
                ["roomCreate"] = false
            },
            ["roomConfig"] = new Dictionary<string, object>
            {
                ["agents"] = new[]
                {
                    new Dictionary<string, object>
                    {
                        ["agentName"] = string.IsNullOrWhiteSpace(opts.AgentDispatchName)
                            ? "mindcare-voice-agent"
                            : opts.AgentDispatchName,
                        ["metadata"] = dispatchMeta
                    }
                }
            }
        };

        var payload = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payloadObj));
        var signingInput = $"{header}.{payload}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(apiSecret!));
        var signature = Base64UrlEncode(hmac.ComputeHash(Encoding.UTF8.GetBytes(signingInput)));

        return ($"{signingInput}.{signature}", exp.UtcDateTime, url!);
    }

    private static string? FirstNonEmpty(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a) ? a : (!string.IsNullOrWhiteSpace(b) ? b : null);

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
