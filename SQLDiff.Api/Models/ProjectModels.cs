namespace SQLDiff.Api.Models;

public class ComparisonProject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? SourceProfileId { get; set; }
    public string? TargetProfileId { get; set; }
    public ConnectionConfig Source { get; set; } = new();
    public ConnectionConfig Target { get; set; } = new();
    public List<string> SelectedItemIds { get; set; } = new();
    public bool HasSelection { get; set; }
    public string Search { get; set; } = "";
    public string TypeFilter { get; set; } = "All";
    public string StatusFilter { get; set; } = "All";
    public string RiskFilter { get; set; } = "All";
}

public class ProjectStorageData
{
    public List<ComparisonProject> Projects { get; set; } = new();
    public List<ComparisonProject> Workspace { get; set; } = new();
    public string ActiveTabId { get; set; } = "";
}

public class WorkspaceRequest
{
    public List<ComparisonProject> Tabs { get; set; } = new();
    public string ActiveTabId { get; set; } = "";
}
