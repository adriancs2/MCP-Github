using MCP_Github.Core;
using MCP_Github.Git;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MCP_Github.Tools
{
    public class LoginTool : ITool
    {
        public string Name => "github_login";
        public string Description => "Sign in to GitHub with the device flow. Without 'profile' it signs in the DEFAULT account (used by every profile that has no login of its own); with 'profile' the account is stored on that profile only, so different repos can use different GitHub accounts. Returns a one-time user_code and opens https://github.com/login/device; show the code to the user, then call github_login_status (same profile) once they have authorized. Tokens are DPAPI-encrypted. Needs an OAuth App Client ID once (client_id; remembered afterwards).";
        public ToolParamList Params => new ToolParamList()
            .String("profile", "Profile to sign in. Omit for the default account.")
            .String("client_id", "Client ID of your GitHub OAuth App with 'Enable Device Flow' ticked. Only needed the first time.")
            .Bool("open_browser", "Open the verification page in the default browser.", defaultValue: true);

        public ToolResult Execute(JObject a) => ToolResult.Success(JsonConvert.SerializeObject(
            GithubAuth.StartLogin(a.Value<string>("client_id"), a.Value<bool?>("open_browser") ?? true, a.Value<string>("profile")), Formatting.Indented));
    }

    public class LoginStatusTool : ITool
    {
        public string Name => "github_login_status";
        public string Description => "Show whether a GitHub sign-in (default account, or 'profile') is waiting for the user, signed in, failed, or signed out. Never returns the token.";
        public ToolParamList Params => new ToolParamList().String("profile", "Profile to check. Omit for the default account.");
        public ToolResult Execute(JObject a) => ToolResult.Success(JsonConvert.SerializeObject(GithubAuth.Status(a.Value<string>("profile")), Formatting.Indented));
    }

    public class WhoAmITool : ITool
    {
        public string Name => "github_whoami";
        public string Description => "Verify against the GitHub API which account a profile (or the default account) will push as.";
        public ToolParamList Params => new ToolParamList().String("profile", "Profile to check. Omit for the default account.");
        public ToolResult Execute(JObject a) => ToolResult.Success(JsonConvert.SerializeObject(GithubAuth.WhoAmI(a.Value<string>("profile")), Formatting.Indented));
    }

    public class LogoutTool : ITool
    {
        public string Name => "github_logout";
        public string Description => "Delete a stored GitHub sign-in from this PC: the default account, or only the given profile's own login (it then falls back to the default account). To fully revoke, also remove the app at https://github.com/settings/applications.";
        public ToolParamList Params => new ToolParamList().String("profile", "Profile whose own login to remove. Omit for the default account.");
        public ToolResult Execute(JObject a)
        {
            string p = a.Value<string>("profile");
            GithubAuth.Logout(p);
            return ToolResult.Success(string.IsNullOrWhiteSpace(p) ? "Default account signed out; token deleted." : $"Profile '{p}' signed out; it now uses the default account (if any).");
        }
    }
}
