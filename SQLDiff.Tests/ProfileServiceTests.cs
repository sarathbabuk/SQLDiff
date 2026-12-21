using System;
using System.IO;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;
using Xunit;

namespace SQLDiff.Tests
{
    public class ProfileServiceTests : IDisposable
    {
        private readonly string _tempFilePath;
        private readonly ProfileService _service;

        public ProfileServiceTests()
        {
            _tempFilePath = Path.Combine(Path.GetTempPath(), "sqldiff_test_" + Guid.NewGuid().ToString("N") + ".json");
            _service = new ProfileService(_tempFilePath);
        }

        public void Dispose()
        {
            if (File.Exists(_tempFilePath))
            {
                try { File.Delete(_tempFilePath); } catch { }
            }
        }

        [Fact]
        public void SaveProfile_Persists_And_Loads_Accurately()
        {
            var profile = new ConnectionProfileDto
            {
                Id = "prof_test_1",
                Name = "Localhost Dev",
                RememberPassword = true,
                Environment = "Development",
                Config = new ConnectionConfig
                {
                    Server = "localhost",
                    Database = "DevelopmentDb",
                    UseSqlAuthentication = true,
                    Username = "sa",
                    Password = "SecretPassword123"
                }
            };

            _service.SaveProfile(profile);

            // Re-instantiate service using same path to simulate next application launch
            var nextLaunchService = new ProfileService(_tempFilePath);
            var data = nextLaunchService.GetAll();

            Assert.Single(data.Profiles);
            var loaded = data.Profiles[0];
            Assert.Equal("Localhost Dev", loaded.Name);
            Assert.Equal("DevelopmentDb", loaded.Config.Database);
            Assert.Equal("sa", loaded.Config.Username);
            Assert.Equal("SecretPassword123", loaded.Config.Password);
            Assert.DoesNotContain("SecretPassword123", File.ReadAllText(_tempFilePath));
            Assert.Contains(PasswordProtector.Prefix, File.ReadAllText(_tempFilePath));
        }

        [Fact]
        public void PasswordIsNotStoredWithoutOptIn()
        {
            var profile = new ConnectionProfileDto { Name = "No secret", Config = new() { Password = "discard-me" } };
            _service.SaveProfile(profile);
            Assert.Empty(Assert.Single(_service.GetAll().Profiles).Config.Password);
            Assert.DoesNotContain("discard-me", File.ReadAllText(_tempFilePath));
            Assert.Equal("discard-me", profile.Config.Password);
        }

        [Fact]
        public void LegacyPlaintextPasswordsAreMigratedOnRead()
        {
            File.WriteAllText(_tempFilePath, "{\"Profiles\":[{\"Name\":\"Legacy\",\"Config\":{\"Password\":\"legacy-secret\"}}]}");
            var profile = Assert.Single(_service.GetAll().Profiles);
            Assert.Equal("legacy-secret", profile.Config.Password);
            Assert.True(profile.RememberPassword);
            Assert.DoesNotContain("legacy-secret", File.ReadAllText(_tempFilePath));
            Assert.Equal("legacy-secret", Assert.Single(new ProfileService(_tempFilePath).GetAll().Profiles).Config.Password);
        }

        [Fact]
        public void TurningOffRememberPasswordRemovesProtectedSecret()
        {
            _service.SaveProfile(new() { Id = "one", Name = "One", RememberPassword = true, Config = new() { Password = "secret" } });
            _service.SaveProfile(new() { Id = "one", Name = "One", RememberPassword = false, Config = new() { Password = "secret" } });
            Assert.Empty(Assert.Single(_service.GetAll().Profiles).Config.Password);
            Assert.DoesNotContain(PasswordProtector.Prefix, File.ReadAllText(_tempFilePath));
        }

        [Fact]
        public void SaveProfile_Updates_Existing_Profile_With_Same_Name()
        {
            var p1 = new ConnectionProfileDto
            {
                Name = "Staging Server",
                Environment = "Staging",
                Config = new ConnectionConfig { Server = "old-server", Database = "OldDb" }
            };
            _service.SaveProfile(p1);

            var p2 = new ConnectionProfileDto
            {
                Name = "Staging Server",
                Environment = "Staging",
                Config = new ConnectionConfig { Server = "new-server", Database = "NewDb" }
            };
            _service.SaveProfile(p2);

            var data = _service.GetAll();
            Assert.Single(data.Profiles);
            Assert.Equal("new-server", data.Profiles[0].Config.Server);
            Assert.Equal("NewDb", data.Profiles[0].Config.Database);
        }

        [Fact]
        public void DeleteProfile_Removes_Profile()
        {
            var p = new ConnectionProfileDto
            {
                Id = "to_delete_id",
                Name = "Temp Profile",
                Config = new ConnectionConfig { Server = "127.0.0.1", Database = "TempDb" }
            };
            _service.SaveProfile(p);
            Assert.Single(_service.GetAll().Profiles);

            _service.DeleteProfile("to_delete_id");
            Assert.Empty(_service.GetAll().Profiles);
        }

        [Fact]
        public void AddRecent_Deduplicates_And_Keeps_Most_Recent_First()
        {
            _service.AddRecent(new RecentConnectionDto { Server = "server1", Database = "db1" });
            _service.AddRecent(new RecentConnectionDto { Server = "server2", Database = "db2" });
            _service.AddRecent(new RecentConnectionDto { Server = "server1", Database = "db1" }); // Duplicate

            var data = _service.GetAll();
            Assert.Equal(2, data.Recents.Count);
            // server1 should be top
            Assert.Equal("server1", data.Recents[0].Server);
            Assert.Equal("server2", data.Recents[1].Server);
        }

        [Fact]
        public void SaveProfile_Supports_Editing_Existing_Profile_By_Id_Even_When_Renamed()
        {
            var initial = new ConnectionProfileDto
            {
                Id = "prof_edit_123",
                Name = "Original Profile Name",
                Environment = "Development",
                Config = new ConnectionConfig { Server = "dev.sql.local", Database = "DevDb", ConnectionTimeout = 15 }
            };
            _service.SaveProfile(initial);

            var edited = new ConnectionProfileDto
            {
                Id = "prof_edit_123",
                Name = "Renamed Profile Name",
                Environment = "Staging",
                Config = new ConnectionConfig { Server = "staging.sql.local", Database = "StagingDb", ConnectionTimeout = 60 }
            };
            _service.SaveProfile(edited);

            var data = _service.GetAll();
            Assert.Single(data.Profiles);
            var updated = data.Profiles[0];
            Assert.Equal("prof_edit_123", updated.Id);
            Assert.Equal("Renamed Profile Name", updated.Name);
            Assert.Equal("Staging", updated.Environment);
            Assert.Equal("staging.sql.local", updated.Config.Server);
            Assert.Equal("StagingDb", updated.Config.Database);
            Assert.Equal(60, updated.Config.ConnectionTimeout);
        }

        [Fact]
        public void ConnectionConfig_ToConnectionString_Uses_Configured_ConnectionTimeout()
        {
            var config = new ConnectionConfig
            {
                Server = "testserver",
                Database = "testdb",
                ConnectionTimeout = 45
            };

            var connStr = config.ToConnectionString();
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connStr);
            Assert.Equal(45, builder.ConnectTimeout);

            // Default fallback when 0 or negative
            config.ConnectionTimeout = 0;
            var defaultConnStr = config.ToConnectionString();
            var defaultBuilder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(defaultConnStr);
            Assert.Equal(15, defaultBuilder.ConnectTimeout);
        }
    }
}
