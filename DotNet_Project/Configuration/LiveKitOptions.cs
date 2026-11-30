namespace DotNet_Project.Configuration;

public class LiveKitOptions
{
    public const string SectionName = "LiveKit";

    public string Url { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ApiSecret { get; set; } = string.Empty;
    public int TokenTtlMinutes { get; set; } = 10;
    public string AgentDispatchName { get; set; } = "mindcare-voice-agent";
    public string ServiceToken { get; set; } = string.Empty;
}
