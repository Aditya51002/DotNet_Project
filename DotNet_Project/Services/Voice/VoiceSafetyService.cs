using DotNet_Project.DTOs;

namespace DotNet_Project.Services.Voice;

public interface IVoiceSafetyService
{
    string ClassifyUserMessage(string voiceMode, string message);
    string ValidateAssistantMessage(string voiceMode, string safetyClassification, string message);
}

public class VoiceSafetyService : IVoiceSafetyService
{
    public string ClassifyUserMessage(string voiceMode, string message)
    {
        if (voiceMode == VoiceModes.ParentBuddy)
        {
            return ParentBuddySafetyEvaluator.IsImmediateDanger(message)
                ? nameof(BuddySafetyTier.ImmediateDanger)
                : nameof(BuddySafetyTier.Ordinary);
        }

        return BuddySafetyEvaluator.Classify(message).ToString();
    }

    public string ValidateAssistantMessage(string voiceMode, string safetyClassification, string message)
    {
        if (voiceMode == VoiceModes.ParentBuddy)
        {
            return ParentBuddySafetyEvaluator.EnsureSafeReply(message);
        }

        var tier = Enum.TryParse<BuddySafetyTier>(safetyClassification, out var parsed)
            ? parsed
            : BuddySafetyTier.Ordinary;
        return BuddySafetyEvaluator.EnsureSafeReply(tier, message);
    }
}
