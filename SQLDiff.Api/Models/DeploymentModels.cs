namespace SQLDiff.Api.Models;

public sealed class DeploymentPlanRequest
{
    public ConnectionConfig Source { get; set; } = new();
    public ConnectionConfig Target { get; set; } = new();
    public List<string> SelectedItemIds { get; set; } = new();
    public string ComparisonFingerprint { get; set; } = "";
    public bool AllowDataLoss { get; set; }
}

public sealed class DeploymentPlanResponse
{
    public bool Success { get; set; } = true;
    public string Message { get; set; } = "";
    public string PlanId { get; set; } = "";
    public string ScriptHash { get; set; } = "";
    public string ConsolidatedScript { get; set; } = "";
    public string RollbackScript { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public bool RequiresRiskAcknowledgment { get; set; }
    public List<string> IncludedItemIds { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public sealed class ApprovedExecutionRequest
{
    public string PlanId { get; set; } = "";
    public string ScriptHash { get; set; } = "";
    public string Script { get; set; } = "";
    public string TargetDatabaseConfirmation { get; set; } = "";
    public bool AcknowledgeRisk { get; set; }
    // Explicitly rejected if a legacy client attempts to bypass forward checks.
    public bool IsRollback { get; set; }
}
