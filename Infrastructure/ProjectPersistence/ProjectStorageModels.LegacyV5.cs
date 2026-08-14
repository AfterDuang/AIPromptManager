using System;
using System.Text.Json.Serialization;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

internal enum LegacyProjectWorkspaceStageV5
{
    Brief = 0,
    ScriptDraft = 1,
    ReferenceAssetsDraft = 2,
    ShotDraft = 3
}

internal sealed class LegacyProjectDocumentV5
{
    [JsonRequired]
    public int SchemaVersion { get; set; }

    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public string Name { get; set; } = string.Empty;

    [JsonRequired]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [JsonRequired]
    public DateTimeOffset UpdatedAtUtc { get; set; }

    [JsonRequired]
    public LegacyStoredWorkspaceDocumentV5 Workspace { get; set; } = new();

    [JsonRequired]
    public StoredProjectAgentConversationDocument AgentConversation { get; set; } =
        new();
}

internal sealed class LegacyStoredWorkspaceDocumentV5
{
    [JsonRequired]
    public LegacyProjectWorkspaceStageV5 Stage { get; set; }

    [JsonRequired]
    public string Brief { get; set; } = string.Empty;

    [JsonRequired]
    public StoredScriptDocument? Script { get; set; }

    [JsonRequired]
    public StoredShotDocument[] Shots { get; set; } = [];

    [JsonRequired]
    public StoredReferenceAssetDocument[] ReferenceAssets { get; set; } = [];

    [JsonRequired]
    public bool IsScriptFrozen { get; set; }

    [JsonRequired]
    public bool AreReferenceAssetsFrozen { get; set; }

    [JsonRequired]
    public long WorkspaceRevision { get; set; }
}
