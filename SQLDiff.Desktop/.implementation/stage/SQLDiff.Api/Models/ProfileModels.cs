using System.Collections.Generic;

namespace SQLDiff.Api.Models
{
    public class ConnectionProfileDto
    {
        public bool RememberPassword { get; set; }
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Environment { get; set; } = "Development";
        public ConnectionConfig Config { get; set; } = new();
        public string UpdatedAt { get; set; } = "";
    }

    public class RecentConnectionDto
    {
        public string Provider { get; set; } = "SqlServer";
        public int? Port { get; set; }
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public bool UseSqlAuthentication { get; set; }
        public string Username { get; set; } = "";
        public string LastUsed { get; set; } = "";
    }

    public class ProfileStorageData
    {
        public List<ConnectionProfileDto> Profiles { get; set; } = new();
        public List<RecentConnectionDto> Recents { get; set; } = new();
    }
}
