using System.Text.Json.Serialization;

namespace DotNet_Project.DTOs;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EvidenceSourceType
{
    MoodEntry,
    JournalEntry,
    Assessment,
    ExerciseSession
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EvidenceStrength
{
    Insufficient,
    Limited,
    Moderate,
    Strong
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FindingCategory
{
    Mood,
    Journal,
    Assessment,
    Activity,
    Coverage
}

public sealed class EvidenceReference
{
    public EvidenceSourceType SourceType { get; set; }
    public string SourceId { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class EvidenceRecordItem
{
    public EvidenceSourceType SourceType { get; init; }
    public string SourceId { get; init; } = string.Empty;
    public string Date { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

/// <summary>
/// Four-layer evidence-grounded finding:
/// 1. Observation (observed facts), 2. Interpretation (possible patterns),
/// 3. Limitations (what cannot be concluded), 4. Recommendation (practical support).
/// </summary>
public sealed class ReportFinding
{
    public string Id { get; set; } = string.Empty;
    public FindingCategory Category { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Observation { get; set; } = string.Empty;
    public List<EvidenceReference> Evidence { get; set; } = new();
    public string Interpretation { get; set; } = string.Empty;
    public EvidenceStrength EvidenceStrength { get; set; } = EvidenceStrength.Insufficient;
    public List<string> Limitations { get; set; } = new();
    public string? Recommendation { get; set; }
}
