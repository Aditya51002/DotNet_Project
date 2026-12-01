using DotNet_Project.DTOs;
using DotNet_Project.Models;

namespace DotNet_Project.Services;

/// <summary>
/// Centralizes child age calculation, supported age-range validation, and neutral pronoun policy.
/// MindCare supports child and teen profiles aged 5 to 18 (inclusive).
/// </summary>
public static class ChildProfilePolicy
{
    public const int MinSupportedAge = 5;
    public const int MaxSupportedAge = 18;

    public static int CalculateAge(DateOnly dateOfBirth, DateOnly? asOfDate = null)
    {
        if (dateOfBirth == default)
        {
            return 0;
        }

        var referenceDate = asOfDate ?? ReportingTimeZone.GetToday();
        var age = referenceDate.Year - dateOfBirth.Year;
        if (dateOfBirth > referenceDate.AddYears(-age))
        {
            age--;
        }

        return age;
    }

    public static (bool IsValid, int Age, bool IsAdultOrOutOfRange, string? ErrorMessage) ValidateDateOfBirth(
        DateOnly dateOfBirth,
        DateOnly? asOfDate = null)
    {
        var referenceDate = asOfDate ?? ReportingTimeZone.GetToday();
        if (dateOfBirth == default)
        {
            return (false, 0, true, "Date of birth is required.");
        }

        if (dateOfBirth > referenceDate)
        {
            return (false, 0, true, "Date of birth cannot be in the future.");
        }

        var age = CalculateAge(dateOfBirth, referenceDate);
        if (age < MinSupportedAge)
        {
            return (false, age, true, $"Child age must be between {MinSupportedAge} and {MaxSupportedAge} years.");
        }

        if (age > MaxSupportedAge)
        {
            return (false, age, true, $"Child age must be between {MinSupportedAge} and {MaxSupportedAge} years (calculated age: {age}). Adult profiles cannot be registered as children.");
        }

        return (true, age, false, null);
    }

    public static ChildProfileReportSummary BuildSummary(ChildProfile child, DateOnly? asOfDate = null)
    {
        if (child.DateOfBirth == default)
        {
            return new ChildProfileReportSummary
            {
                ChildProfileId = child.Id,
                ChildName = child.ChildName,
                DateOfBirth = child.DateOfBirth,
                CalculatedAge = 0,
                IsSupportedChildAge = false,
                IsAdultOrOutOfRange = true,
                ProfileClassification = "MissingDob",
                GradeOrAgeGroup = child.GradeOrAgeGroup,
                PreferredPronoun = "they/them"
            };
        }

        var age = CalculateAge(child.DateOfBirth, asOfDate);
        var isSupported = age >= MinSupportedAge && age <= MaxSupportedAge;
        var classification = age switch
        {
            > MaxSupportedAge => "AdultOrOutOfRange",
            < MinSupportedAge => "Underage",
            >= 13 => "Teen",
            _ => "Child"
        };

        return new ChildProfileReportSummary
        {
            ChildProfileId = child.Id,
            ChildName = child.ChildName,
            DateOfBirth = child.DateOfBirth,
            CalculatedAge = age,
            IsSupportedChildAge = isSupported,
            IsAdultOrOutOfRange = !isSupported,
            ProfileClassification = classification,
            GradeOrAgeGroup = child.GradeOrAgeGroup,
            PreferredPronoun = "they/them"
        };
    }

    public static string FormatAgeDisplay(ChildProfileReportSummary summary)
    {
        if (summary.ProfileClassification == "MissingDob")
        {
            return "Date of birth not provided";
        }

        if (summary.IsAdultOrOutOfRange)
        {
            return $"Adult / Out-of-Range Profile (Age {summary.CalculatedAge})";
        }

        return !string.IsNullOrWhiteSpace(summary.GradeOrAgeGroup) &&
               !summary.GradeOrAgeGroup.Trim().Equals($"Age {summary.CalculatedAge}", StringComparison.OrdinalIgnoreCase)
            ? $"Age {summary.CalculatedAge} · {summary.GradeOrAgeGroup.Trim()}"
            : $"Age {summary.CalculatedAge}";
    }
}
