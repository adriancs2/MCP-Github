using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MCP_Github.Git
{
    public static class ProfileStore
    {
        public static string ProfilesRoot
        {
            get
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string SanitizeProfileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Profile name is required.");

            string trimmed = name.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                trimmed = trimmed.Replace(c, '_');

            if (trimmed.Contains("..") || trimmed.Contains("/") || trimmed.Contains("\\"))
                throw new ArgumentException("Invalid profile name.");

            return trimmed;
        }

        public static string GetProfileDir(string profileName) => Path.Combine(ProfilesRoot, SanitizeProfileName(profileName));
        public static string GetConfigPath(string profileName) => Path.Combine(GetProfileDir(profileName), "git_config.json");
        public static bool Exists(string profileName) => File.Exists(GetConfigPath(profileName));

        public static GitProfileConfig Load(string profileName)
        {
            string path = GetConfigPath(profileName);
            if (!File.Exists(path))
                throw new ArgumentException($"Profile '{profileName}' not found. Use git_list_profiles to see saved profiles.");

            var cfg = JsonConvert.DeserializeObject<GitProfileConfig>(File.ReadAllText(path, Encoding.UTF8));
            if (cfg == null)
                throw new InvalidDataException($"Profile '{profileName}' config is invalid.");
            if (string.IsNullOrWhiteSpace(cfg.ProfileName))
                cfg.ProfileName = profileName;
            return cfg;
        }

        public static void Save(GitProfileConfig config)
        {
            string safeName = SanitizeProfileName(config.ProfileName);
            config.ProfileName = safeName;
            string dir = GetProfileDir(safeName);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(GetConfigPath(safeName), JsonConvert.SerializeObject(config, Formatting.Indented), new UTF8Encoding(false));
        }

        public static void Delete(string profileName)
        {
            string dir = GetProfileDir(profileName);
            if (!File.Exists(GetConfigPath(profileName)))
                throw new ArgumentException($"Profile '{profileName}' not found.");
            Directory.Delete(dir, recursive: true);
        }

        public static List<PublicProfileSummary> ListPublicSummaries()
        {
            var list = new List<PublicProfileSummary>();
            foreach (string dir in Directory.GetDirectories(ProfilesRoot).OrderBy(d => d))
            {
                string cfgPath = Path.Combine(dir, "git_config.json");
                if (!File.Exists(cfgPath)) continue;
                try
                {
                    var cfg = JsonConvert.DeserializeObject<GitProfileConfig>(File.ReadAllText(cfgPath, Encoding.UTF8));
                    if (cfg == null) continue;
                    list.Add(ToSummary(cfg, Path.GetFileName(dir)));
                }
                catch { }
            }
            return list;
        }

        public static PublicProfileSummary ToSummary(GitProfileConfig cfg, string fallbackName = null)
        {
            string auth;
            if (!string.IsNullOrEmpty(cfg.TokenEncrypted))
                auth = "profile" + (string.IsNullOrEmpty(cfg.GithubLogin ?? cfg.GithubUsername) ? " token" : $" ({cfg.GithubLogin ?? cfg.GithubUsername})");
            else
            {
                var acct = GithubAuth.LoadAccount();
                auth = acct != null ? $"default account ({acct.Login})" : "git credential manager";
            }

            return new PublicProfileSummary
            {
                GithubLogin = cfg.GithubLogin,
                Auth = auth,
                RepoExists = !string.IsNullOrWhiteSpace(cfg.RepoPath) && Directory.Exists(cfg.RepoPath),
                ProfileName = string.IsNullOrWhiteSpace(cfg.ProfileName) ? fallbackName : cfg.ProfileName,
                RepoPath = cfg.RepoPath,
                Remote = cfg.Remote,
                Branch = cfg.Branch,
                AuthorName = cfg.AuthorName,
                AuthorEmail = cfg.AuthorEmail,
                GithubUsername = cfg.GithubUsername,
                HasToken = !string.IsNullOrEmpty(cfg.TokenEncrypted)
            };
        }

        // ---- DPAPI token protection (current Windows user) ----

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return null;
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(data);
        }

        public static string Unprotect(string encrypted)
        {
            if (string.IsNullOrEmpty(encrypted)) return null;
            byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }

        public static string TryUnprotect(string encrypted)
        {
            try { return Unprotect(encrypted); } catch { return null; }
        }

        /// <summary>Builds the context for a tool call from either a profile or a raw repo_path.</summary>
        public static RepoContext Resolve(string profileName, string repoPath)
        {
            var ctx = new RepoContext();
            if (!string.IsNullOrWhiteSpace(profileName))
            {
                var cfg = Load(profileName);
                ctx.RepoPath = cfg.RepoPath;
                ctx.Remote = string.IsNullOrWhiteSpace(cfg.Remote) ? "origin" : cfg.Remote;
                ctx.Branch = cfg.Branch;
                ctx.AuthorName = cfg.AuthorName;
                ctx.AuthorEmail = cfg.AuthorEmail;
                ctx.GithubUsername = cfg.GithubUsername;
                ctx.Token = TryUnprotect(cfg.TokenEncrypted);
            }
            if (!string.IsNullOrWhiteSpace(repoPath))
                ctx.RepoPath = repoPath;

            // Fall back to the account from github_login for auth and commit identity.
            if (string.IsNullOrEmpty(ctx.Token))
            {
                var acct = GithubAuth.LoadAccount();
                string token = GithubAuth.AccountToken();
                if (acct != null && token != null)
                {
                    ctx.Token = token;
                    ctx.GithubUsername = acct.Login;
                    if (string.IsNullOrWhiteSpace(ctx.AuthorName)) ctx.AuthorName = acct.Name;
                    if (string.IsNullOrWhiteSpace(ctx.AuthorEmail)) ctx.AuthorEmail = acct.Email;
                }
            }

            if (string.IsNullOrWhiteSpace(ctx.RepoPath))
                throw new ArgumentException("Pass either 'profile' or 'repo_path'.");
            if (!Directory.Exists(ctx.RepoPath))
                throw new ArgumentException($"Repository folder not found: {ctx.RepoPath}");
            return ctx;
        }
    }
}
