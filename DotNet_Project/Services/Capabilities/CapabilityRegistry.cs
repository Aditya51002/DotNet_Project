using DotNet_Project.DTOs;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Services.Capabilities;

public interface ICapabilityRegistry
{
    CapabilityDefinition? Get(string capabilityId);
    IReadOnlyCollection<CapabilityDefinition> GetAll();
    bool Exists(string capabilityId);
}

public sealed class CapabilityRegistry : ICapabilityRegistry
{
    private readonly Dictionary<string, CapabilityDefinition> _definitions;

    [ActivatorUtilitiesConstructor]
    public CapabilityRegistry() : this(BuildInitialCatalogue())
    {
    }

    public CapabilityRegistry(IEnumerable<CapabilityDefinition> definitions)
    {
        _definitions = new Dictionary<string, CapabilityDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in definitions)
        {
            if (!_definitions.TryAdd(def.Id, def))
            {
                throw new InvalidOperationException($"Duplicate capability id '{def.Id}' in registry.");
            }
        }
    }

    public CapabilityDefinition? Get(string capabilityId)
    {
        if (string.IsNullOrWhiteSpace(capabilityId)) return null;
        return _definitions.TryGetValue(capabilityId.Trim(), out var def) ? def : null;
    }

    public IReadOnlyCollection<CapabilityDefinition> GetAll() => _definitions.Values.ToList();

    public bool Exists(string capabilityId) => Get(capabilityId) is not null;

    private static IReadOnlyList<CapabilityDefinition> BuildInitialCatalogue() =>
    [
        new CapabilityDefinition
        {
            Id = "breathing.start",
            Name = "Start Breathing Exercise",
            Description = "Launch a guided breathing exercise in Relaxation Corner.",
            Category = CapabilityCategory.WellbeingExercise,
            RiskLevel = CapabilityRiskLevel.Low,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            RequiresConfirmation = false,
            RequiresChildOwnership = true,
            IsEnabled = true,
            Parameters =
            [
                new CapabilityParameterDefinition
                {
                    Name = "style",
                    Type = CapabilityParameterType.Enum,
                    Required = false,
                    AllowedValues = ["Box", "Gentle"]
                },
                new CapabilityParameterDefinition
                {
                    Name = "durationMinutes",
                    Type = CapabilityParameterType.Integer,
                    Required = false,
                    MinValue = 1,
                    MaxValue = 15
                }
            ]
        },
        new CapabilityDefinition
        {
            Id = "game.start",
            Name = "Start Interactive Wellbeing Activity",
            Description = "Start a calming sensory grounding or affirmation activity.",
            Category = CapabilityCategory.WellbeingExercise,
            RiskLevel = CapabilityRiskLevel.Low,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            RequiresConfirmation = false,
            RequiresChildOwnership = true,
            IsEnabled = true,
            Parameters =
            [
                new CapabilityParameterDefinition
                {
                    Name = "gameType",
                    Type = CapabilityParameterType.Enum,
                    Required = true,
                    AllowedValues = ["Grounding", "Affirmations"]
                }
            ]
        },
        new CapabilityDefinition
        {
            Id = "journal.draft",
            Name = "Generate Journal Draft",
            Description = "Prepare an optional, editable reflection draft for the child.",
            Category = CapabilityCategory.MoodAndJournal,
            RiskLevel = CapabilityRiskLevel.Low,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            RequiresConfirmation = false,
            RequiresChildOwnership = true,
            IsEnabled = true,
            Parameters =
            [
                new CapabilityParameterDefinition { Name = "topic", Type = CapabilityParameterType.String, Required = false, MaxLength = 200 },
                new CapabilityParameterDefinition { Name = "emotion", Type = CapabilityParameterType.String, Required = false, MaxLength = 50 }
            ]
        },
        new CapabilityDefinition
        {
            Id = "journal.submit",
            Name = "Submit Daily Journal Entry",
            Description = "Persist a child's private daily journal entry (requires explicit confirmation).",
            Category = CapabilityCategory.MoodAndJournal,
            RiskLevel = CapabilityRiskLevel.Medium,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            RequiresConfirmation = true,
            RequiresChildOwnership = true,
            IsEnabled = true,
            Parameters =
            [
                new CapabilityParameterDefinition { Name = "bestPart", Type = CapabilityParameterType.String, Required = true, MaxLength = 2000 },
                new CapabilityParameterDefinition { Name = "difficultPart", Type = CapabilityParameterType.String, Required = true, MaxLength = 2000 },
                new CapabilityParameterDefinition { Name = "dayDescription", Type = CapabilityParameterType.String, Required = true, MaxLength = 2000 },
                new CapabilityParameterDefinition { Name = "helpRequired", Type = CapabilityParameterType.String, Required = false, MaxLength = 2000 },
                new CapabilityParameterDefinition { Name = "emotion", Type = CapabilityParameterType.String, Required = false, MaxLength = 50 }
            ]
        },
        new CapabilityDefinition
        {
            Id = "mood.record",
            Name = "Record Mood Check-In",
            Description = "Record a child's current mood check-in.",
            Category = CapabilityCategory.MoodAndJournal,
            RiskLevel = CapabilityRiskLevel.Low,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            RequiresConfirmation = false,
            RequiresChildOwnership = true,
            IsEnabled = true,
            Parameters =
            [
                new CapabilityParameterDefinition
                {
                    Name = "mood",
                    Type = CapabilityParameterType.Enum,
                    Required = true,
                    AllowedValues = ["Great", "Good", "Okay", "Low", "Worried"]
                },
                new CapabilityParameterDefinition { Name = "reason", Type = CapabilityParameterType.String, Required = false, MaxLength = 300 }
            ]
        },
        new CapabilityDefinition
        {
            Id = "assessment.start",
            Name = "Start Wellbeing Assessment",
            Description = "Begin a 10-question wellbeing reflection check-in (requires confirmation).",
            Category = CapabilityCategory.Assessment,
            RiskLevel = CapabilityRiskLevel.Medium,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            RequiresConfirmation = true,
            RequiresChildOwnership = true,
            IsEnabled = true,
            Parameters = []
        },
        new CapabilityDefinition
        {
            Id = "activity.recommend",
            Name = "Recommend Wellbeing Activity",
            Description = "Suggest an optional age-appropriate wellbeing activity for the user or owned child.",
            Category = CapabilityCategory.ActivityRecommendation,
            RiskLevel = CapabilityRiskLevel.Low,
            AllowedRoles = ["Child", "Parent"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy, VoiceModes.ParentBuddy],
            RequiresConfirmation = false,
            RequiresChildOwnership = true,
            IsEnabled = true,
            Parameters =
            [
                new CapabilityParameterDefinition
                {
                    Name = "category",
                    Type = CapabilityParameterType.Enum,
                    Required = false,
                    AllowedValues = ActionItemCategories.All
                },
                new CapabilityParameterDefinition
                {
                    Name = "childProfileId",
                    Type = CapabilityParameterType.Integer,
                    Required = false,
                    MinValue = 1
                }
            ]
        }
    ];
}
