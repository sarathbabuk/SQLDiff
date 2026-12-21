using System.Text.Json;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services;

public sealed class ProjectService
{
    private static readonly object FileLock = new();
    private readonly string _path;
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public ProjectService(string? customPath = null) => _path = customPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SQLDiff", "projects.json");

    public ProjectStorageData GetAll()
    {
        lock (FileLock)
            return File.Exists(_path) ? JsonSerializer.Deserialize<ProjectStorageData>(File.ReadAllText(_path), Options) ?? new() : new();
    }

    public ProjectStorageData Save(ComparisonProject project)
    {
        lock (FileLock)
        {
            var data = GetAll();
            project = Clean(project);
            if (string.IsNullOrWhiteSpace(project.Id)) project.Id = Guid.NewGuid().ToString("N");
            data.Projects.RemoveAll(p => p.Id == project.Id);
            data.Projects.Add(project);
            Write(data);
            return data;
        }
    }

    public ProjectStorageData Delete(string id)
    {
        lock (FileLock)
        {
            var data = GetAll();
            data.Projects.RemoveAll(p => p.Id == id);
            Write(data);
            return data;
        }
    }

    public void SaveWorkspace(WorkspaceRequest workspace)
    {
        lock (FileLock)
        {
            var data = GetAll();
            data.Workspace = workspace.Tabs.Select(Clean).ToList();
            data.ActiveTabId = workspace.ActiveTabId;
            Write(data);
        }
    }

    private static ComparisonProject Clean(ComparisonProject project)
    {
        var copy = JsonSerializer.Deserialize<ComparisonProject>(JsonSerializer.Serialize(project, Options), Options)!;
        copy.Source ??= new();
        copy.Target ??= new();
        copy.Source.Password = "";
        copy.Target.Password = "";
        return copy;
    }

    private void Write(ProjectStorageData data)
    {
        // Apply the credential boundary on every write, including existing records.
        data.Projects = data.Projects.Select(Clean).ToList();
        data.Workspace = data.Workspace.Select(Clean).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(data, Options));
        File.Move(temporary, _path, true);
    }
}
