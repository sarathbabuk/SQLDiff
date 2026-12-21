using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Tests;

public class ProjectServiceTests
{
    [Fact]
    public void ProjectsAndWorkspaceRoundTripWithoutCredentials()
    {
        string path = Path.Combine(Path.GetTempPath(), "sqldiff-project-" + Guid.NewGuid() + ".json");
        try
        {
            var service = new ProjectService(path);
            var project = new ComparisonProject { Id = "one", Name = "Release", SourceProfileId = "dev", Source = new() { Server = "server", Password = "secret-source" }, Target = new() { Password = "secret-target" }, HasSelection = true, SelectedItemIds = ["table_one"], RiskFilter = "High" };
            service.Save(project);
            service.SaveWorkspace(new() { Tabs = [project], ActiveTabId = "one" });
            var data = new ProjectService(path).GetAll();
            Assert.Equal("High", Assert.Single(data.Projects).RiskFilter);
            Assert.Equal("dev", Assert.Single(data.Workspace).SourceProfileId);
            Assert.Equal("one", data.ActiveTabId);
            Assert.Equal("secret-source", project.Source.Password); // Caller remains untouched.
            Assert.DoesNotContain("secret-", File.ReadAllText(path));
            service.Delete("one");
            Assert.Empty(service.GetAll().Projects);
            Assert.Single(service.GetAll().Workspace);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
