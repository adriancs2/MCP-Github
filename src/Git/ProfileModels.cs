using Newtonsoft.Json;

namespace MCP_Github.Git
{
    /// <summary>Stored on disk as profiles/{name}/git_config.json.</summary>
    public class GitProfileConfig
    {
        [JsonProperty("profile_name")] public string ProfileName { get; set; }
        [JsonProperty("repo_path")] public string RepoPath { get; set; }
        [JsonProperty("remote")] public string Remote { get; set; } = "origin";
        [JsonProperty("branch")] public string Branch { get; set; }
        [JsonProperty("author_name")] public string AuthorName { get; set; }
        [JsonProperty("author_email")] public string AuthorEmail { get; set; }
        [JsonProperty("github_username")] public string GithubUsername { get; set; }
        /// <summary>Account confirmed by github_login for this profile (null for a manually pasted token).</summary>
        [JsonProperty("github_login")] public string GithubLogin { get; set; }
        /// <summary>DPAPI (CurrentUser) encrypted, base64.</summary>
        [JsonProperty("token_encrypted")] public string TokenEncrypted { get; set; }
    }

    public class PublicProfileSummary
    {
        [JsonProperty("profile_name")] public string ProfileName { get; set; }
        [JsonProperty("repo_path")] public string RepoPath { get; set; }
        [JsonProperty("remote")] public string Remote { get; set; }
        [JsonProperty("branch")] public string Branch { get; set; }
        [JsonProperty("author_name")] public string AuthorName { get; set; }
        [JsonProperty("author_email")] public string AuthorEmail { get; set; }
        [JsonProperty("github_username")] public string GithubUsername { get; set; }
        [JsonProperty("has_token")] public bool HasToken { get; set; }
        [JsonProperty("github_login", NullValueHandling = NullValueHandling.Ignore)] public string GithubLogin { get; set; }
        /// <summary>Which credentials push/pull will use: "profile", "default account (login)", or "git credential manager".</summary>
        [JsonProperty("auth")] public string Auth { get; set; }
        [JsonProperty("repo_exists")] public bool RepoExists { get; set; }
    }

    /// <summary>Resolved settings for one git operation (profile or ad-hoc repo_path).</summary>
    public class RepoContext
    {
        public string RepoPath;
        public string Remote = "origin";
        public string Branch;
        public string AuthorName;
        public string AuthorEmail;
        public string GithubUsername;
        public string Token;
    }
}
