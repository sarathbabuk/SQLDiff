namespace SQLDiff.Api.Models;

public class PreflightRequest
{
    public ConnectionConfig Source { get; set; } = new();
    public ConnectionConfig Target { get; set; } = new();
    public List<string> SelectedItemIds { get; set; } = new();
    public string ComparisonFingerprint { get; set; } = "";
}

public class PreflightIssue
{
    public string ObjectName { get; set; } = "";
    public string Severity { get; set; } = "Info";
    public string Message { get; set; } = "";
    public long? AffectedRows { get; set; }
}

public class PreflightResult
{
    public List<PreflightIssue> Issues { get; set; } = new();
    public bool CanExecute => Issues.All(i => i.Severity != "Blocker");
    public string Fingerprint { get; set; } = "";
}
