using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.DTOs;
using DotNet_Project.Models;

namespace DotNet_Project.Services.Capabilities;

public static partial class ChildCapabilityIntentDetector
{
    private static readonly (string Keyword, string Mood)[] MoodKeywords =
    [
        ("great", "Great"),
        ("happy", "Great"),
        ("khush", "Great"),
        ("good", "Good"),
        ("okay", "Okay"),
        ("fine", "Okay"),
        ("calm", "Okay"),
        ("low", "Low"),
        ("sad", "Low"),
        ("down", "Low"),
        ("udaas", "Low"),
        ("worried", "Worried"),
        ("stressed", "Worried"),
        ("anxious", "Worried"),
        ("nervous", "Worried")
    ];

    [GeneratedRegex(@"\b(yes|yeah|sure|ok|okay|please|haan|हाँ)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AffirmativeRegex();

    [GeneratedRegex(@"\b(yes|confirm|please save|go ahead|haan|हाँ)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ConfirmRegex();

    [GeneratedRegex(@"\b(i feel stressed|i am stressed|feeling stressed|i feel anxious|i am nervous|stressed about)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StressOfferRegex();

    public static bool ShouldOfferBreathing(string message) =>
        !string.IsNullOrWhiteSpace(message) && StressOfferRegex().IsMatch(message);

    public static CapabilityExecutionRequest? Detect(
        string message,
        IReadOnlyList<ChatMessage> recentHistory,
        string conversationId)
    {
        var cleaned = (message ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleaned)) return null;

        // Safety gate always runs before ordinary capabilities.
        if (BuddySafetyEvaluator.Classify(cleaned) == BuddySafetyTier.ImmediateDanger)
        {
            return null;
        }

        // Conversation continuity: child accepted an offered breathing exercise on the prior turn.
        var lastBuddyMessage = recentHistory.LastOrDefault(m => string.Equals(m.Sender, "buddy", StringComparison.OrdinalIgnoreCase));
        if (lastBuddyMessage is not null &&
            lastBuddyMessage.Message.Contains("breathing exercise", StringComparison.OrdinalIgnoreCase) &&
            AffirmativeRegex().IsMatch(cleaned))
        {
            return BuildRequest("breathing.start", new { style = "Gentle", durationMinutes = 3 }, conversationId);
        }

        var lower = cleaned.ToLowerInvariant();

        if (ContainsAny(lower, "breathing exercise", "start breathing", "help me calm down", "calm down", "i want to relax", "help me relax", "box breathing", "gentle breathing", "सांस लेने"))
        {
            var style = lower.Contains("box") ? "Box" : "Gentle";
            return BuildRequest("breathing.start", new { style, durationMinutes = 3 }, conversationId);
        }

        if (ContainsAny(lower, "play a game", "memory game", "i am bored", "i'm bored", "fun challenge", "grounding game", "grounding exercise", "affirmations"))
        {
            var gameType = lower.Contains("affirmation") ? "Affirmations" : "Grounding";
            return BuildRequest("game.start", new { gameType }, conversationId);
        }

        if (ContainsAny(lower, "save this in my journal", "submit my journal", "save my journal"))
        {
            return new CapabilityExecutionRequest
            {
                CapabilityId = "journal.submit",
                SessionId = conversationId,
                CorrelationId = Guid.NewGuid().ToString("N"),
                ConfirmedByUser = ConfirmRegex().IsMatch(lower),
                Parameters = JsonSerializer.SerializeToElement(new { })
            };
        }

        if (ContainsAny(lower, "write about my day", "write in my journal", "journal draft", "help me journal", "express my feelings", "what to write in my journal"))
        {
            return BuildRequest("journal.draft", new { topic = "your day" }, conversationId);
        }

        if (ContainsAny(lower, "record how i feel", "record my mood", "log my mood", "save my mood", "check in my mood", "mood check-in", "mood checkin", "मेरा मूड"))
        {
            string? detectedMood = null;
            foreach (var (keyword, mood) in MoodKeywords)
            {
                if (lower.Contains(keyword, StringComparison.Ordinal))
                {
                    detectedMood = mood;
                    break;
                }
            }

            object payload = detectedMood is not null
                ? new { mood = detectedMood, reason = cleaned.Length <= 250 ? cleaned : cleaned[..250] }
                : new { };

            return BuildRequest("mood.record", payload, conversationId);
        }

        return null;
    }

    private static CapabilityExecutionRequest BuildRequest(string capabilityId, object parameters, string conversationId) =>
        new()
        {
            CapabilityId = capabilityId,
            SessionId = conversationId,
            CorrelationId = Guid.NewGuid().ToString("N"),
            Parameters = JsonSerializer.SerializeToElement(parameters)
        };

    private static bool ContainsAny(string text, params string[] phrases)
    {
        foreach (var phrase in phrases)
        {
            if (text.Contains(phrase, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
