"""Contract tests verifying Python HttpCapabilityClient parses ASP.NET H3 registry responses."""

import pytest

from apps.agent.worker.capability_client import HttpCapabilityClient
from apps.agent.worker.errors import CapabilityRegistryUnavailableError


def test_parse_aspnet_worker_capabilities_payload():
    sample_aspnet_json = [
        {
            "id": "journal.submit",
            "name": "Submit Daily Journal Entry",
            "description": "Persist a child's private daily journal entry (requires explicit confirmation).",
            "category": "MoodAndJournal",
            "riskLevel": "Medium",
            "allowedRoles": ["Child"],
            "allowedBuddyModes": ["ChildBuddy"],
            "requiresConfirmation": True,
            "requiresChildOwnership": True,
            "isEnabled": True,
            "version": "1.0",
            "tags": ["journal"],
            "parameters": [
                {"name": "bestPart", "type": "String", "required": True, "maxLength": 2000},
                {"name": "emotion", "type": "String", "required": False, "maxLength": 50},
            ],
        },
        {
            "id": "insights.get_weekly",
            "name": "Get Parent Weekly Insights",
            "description": "Retrieve parent-safe weekly wellbeing insights.",
            "category": "InsightsAndReports",
            "riskLevel": "ReadOnly",
            "allowedRoles": ["Parent"],
            "requiresConfirmation": False,
            "isEnabled": True,
            "version": "1.0",
            "tags": ["insights", "parent"],
            "parameters": [{"name": "childProfileId", "type": "Integer", "required": True}],
        },
    ]

    child_specs = HttpCapabilityClient.parse_registry_payload(sample_aspnet_json, "Child")
    assert len(child_specs) == 1
    assert child_specs[0].capability_id == "journal.submit"
    assert child_specs[0].requires_confirmation is True
    assert child_specs[0].required_parameters == ["bestPart"]
    assert child_specs[0].risk_level == "Medium"
    assert child_specs[0].version == "1.0"

    parent_specs = HttpCapabilityClient.parse_registry_payload(sample_aspnet_json, "Parent")
    assert len(parent_specs) == 1
    assert parent_specs[0].capability_id == "insights.get_weekly"
    assert parent_specs[0].risk_level == "ReadOnly"


def test_parse_invalid_registry_payload_fails_safely():
    with pytest.raises(CapabilityRegistryUnavailableError):
        HttpCapabilityClient.parse_registry_payload({"not": "a list"}, "Child")

    with pytest.raises(CapabilityRegistryUnavailableError):
        HttpCapabilityClient.parse_registry_payload([{"name": "MissingId"}], "Child")
