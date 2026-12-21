using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SQLDiff.Api.Models;

namespace SQLDiff.Api.Services
{
    public class ProfileService
    {
        private static readonly object _fileLock = new();
        private readonly string _filePath;

        public ProfileService(string? customPath = null)
        {
            if (!string.IsNullOrEmpty(customPath))
            {
                _filePath = customPath;
            }
            else
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var folder = Path.Combine(appData, "SQLDiff");
                _filePath = Path.Combine(folder, "profiles.json");
            }
        }

        private PasswordProtector Protector => new PasswordProtector(Path.Combine(Path.GetDirectoryName(_filePath)!, ".keys"));

        public ProfileStorageData GetAll()
        {
            lock (_fileLock)
            {
                EnsureFileExists();
                var json = File.ReadAllText(_filePath);
                var data = JsonSerializer.Deserialize<ProfileStorageData>(json, JsonOptions) ?? new ProfileStorageData();
                bool migrate = false;
                foreach (var profile in data.Profiles)
                {
                    if (string.IsNullOrEmpty(profile.Config.Password)) continue;
                    bool encrypted = profile.Config.Password.StartsWith(PasswordProtector.Prefix, StringComparison.Ordinal);
                    // Existing plaintext passwords are migrated once; unreadable protected data fails visibly.
                    if (!encrypted) { profile.RememberPassword = true; migrate = true; }
                    profile.Config.Password = Protector.Unprotect(profile.Config.Password);
                }
                if (migrate) SaveAll(data);
                return data;
            }
        }

        public List<ConnectionProfileDto> SaveProfile(ConnectionProfileDto profile)
        {
            lock (_fileLock)
            {
                var data = GetAll();

                int existingIndex = -1;
                if (!string.IsNullOrWhiteSpace(profile.Id))
                {
                    existingIndex = data.Profiles.FindIndex(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
                }

                if (existingIndex < 0)
                {
                    existingIndex = data.Profiles.FindIndex(p => p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase));
                }

                if (string.IsNullOrWhiteSpace(profile.Id))
                {
                    profile.Id = existingIndex >= 0 ? data.Profiles[existingIndex].Id : "prof_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }

                // Clone caller-owned data so persistence never mutates a live connection.
                profile = JsonSerializer.Deserialize<ConnectionProfileDto>(JsonSerializer.Serialize(profile, JsonOptions), JsonOptions)!;
                if (profile.RememberPassword && string.IsNullOrEmpty(profile.Config.Password) && existingIndex >= 0)
                {
                    var old = data.Profiles[existingIndex];
                    if (old.Config.Provider == profile.Config.Provider && old.Config.Port == profile.Config.Port && old.Config.Authentication == profile.Config.Authentication && old.Config.Encrypt == profile.Config.Encrypt && old.Config.TrustServerCertificate == profile.Config.TrustServerCertificate && old.Config.Database == profile.Config.Database && old.Config.Server == profile.Config.Server && old.Config.Username == profile.Config.Username && old.Config.UseSqlAuthentication == profile.Config.UseSqlAuthentication)
                        profile.Config.Password = old.Config.Password;
                }
                if (!profile.RememberPassword) profile.Config.Password = "";
                profile.Config.CredentialProfileId = null;
                profile.UpdatedAt = DateTime.UtcNow.ToString("o");

                if (existingIndex >= 0)
                {
                    data.Profiles[existingIndex] = profile;
                }
                else
                {
                    data.Profiles.Add(profile);
                }

                SaveAll(data);
                return data.Profiles;
            }
        }

        public List<ConnectionProfileDto> DeleteProfile(string id)
        {
            lock (_fileLock)
            {
                var data = GetAll();
                data.Profiles.RemoveAll(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                SaveAll(data);
                return data.Profiles;
            }
        }

        public List<RecentConnectionDto> AddRecent(RecentConnectionDto recent)
        {
            if (string.IsNullOrWhiteSpace(recent.Server) || string.IsNullOrWhiteSpace(recent.Database))
            {
                return GetAll().Recents;
            }

            lock (_fileLock)
            {
                var data = GetAll();
                recent.LastUsed = DateTime.UtcNow.ToString("o");

                // Remove duplicate server+database
                data.Recents.RemoveAll(r => 
                    r.Provider == recent.Provider && r.Port == recent.Port && r.Server.Equals(recent.Server, StringComparison.OrdinalIgnoreCase) && 
                    r.Database.Equals(recent.Database, StringComparison.OrdinalIgnoreCase));

                // Insert at front, keep up to 10
                data.Recents.Insert(0, recent);
                if (data.Recents.Count > 10)
                {
                    data.Recents = data.Recents.Take(10).ToList();
                }

                SaveAll(data);
                return data.Recents;
            }
        }

        private void SaveAll(ProfileStorageData data)
        {
            EnsureFileExists();
            var stored = JsonSerializer.Deserialize<ProfileStorageData>(JsonSerializer.Serialize(data, JsonOptions), JsonOptions)!;
            foreach (var profile in stored.Profiles)
                profile.Config.Password = profile.RememberPassword ? Protector.Protect(profile.Config.Password) : "";
            var json = JsonSerializer.Serialize(stored, JsonOptions);
            var temporary = _filePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, _filePath, true);
        }

        private void EnsureFileExists()
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (!File.Exists(_filePath))
            {
                var initialData = new ProfileStorageData();
                var json = JsonSerializer.Serialize(initialData, JsonOptions);
                File.WriteAllText(_filePath, json);
            }
        }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };
    }
}
