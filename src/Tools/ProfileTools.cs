using MCP_Github.Core;
using MCP_Github.Git;
using MCP_Github.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MCP_Github.Tools
{
    internal static class NativeWin
    {
        public const int SW_HIDE = 0;
        public const int SW_SHOWNORMAL = 1;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);
    }

    internal static class UiRunner
    {
        /// <summary>Shows the editor on its own STA thread and returns the result plus a dialog report.</summary>
        public static (DialogResult Result, string SavedProfile, JObject DialogInfo) ShowProfileDialog(string existingProfile, ProfileDraft prefill)
        {
            DialogResult result = DialogResult.Cancel;
            string savedName = null;
            JObject info = null;
            Exception threadEx = null;

            var t = new Thread(() =>
            {
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var form = new ProfileEditorForm(existingProfile, prefill))
                    {
                        form.TopMost = true;
                        form.StartPosition = FormStartPosition.CenterScreen;
                        // Hosts launch MCP servers hidden (SW_HIDE in STARTUPINFO), which Windows applies to the
                        // first ShowWindow call. Spend it here so the dialog actually appears.
                        NativeWin.ShowWindow(form.Handle, NativeWin.SW_HIDE);
                        form.Shown += (s, e) =>
                        {
                            if (!NativeWin.IsWindowVisible(form.Handle))
                                NativeWin.ShowWindow(form.Handle, NativeWin.SW_SHOWNORMAL);
                            form.Activate();
                            form.BringToFront();
                        };
                        result = form.ShowDialog();
                        savedName = form.SavedProfileName;
                        info = BuildDialogResult(form, result, existingProfile);
                    }
                }
                catch (Exception ex) { threadEx = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (threadEx != null) throw threadEx;
            return (result, savedName, info);
        }

        private static JObject BuildDialogResult(ProfileEditorForm form, DialogResult result, string existingProfile)
        {
            bool saved = result == DialogResult.OK && !string.IsNullOrEmpty(form.SavedProfileName);
            var changes = new JArray(form.GetChangedFields());
            string login = form.GetLoginState();
            if (login != "unchanged") changes.Add("github_login");
            bool tested = form.TestAttempts > 0;

            string closedText;
            switch (form.ClosedBy)
            {
                case "save": closedText = "clicked [Save Profile]"; break;
                case "cancel": closedText = "clicked [Cancel]"; break;
                case "escape_key": closedText = "pressed Esc"; break;
                case "window_x": closedText = "closed the window with the X"; break;
                default: closedText = "closed the dialog (" + form.ClosedBy + ")"; break;
            }

            string testText = !tested ? "did not test the repository"
                : form.LastTestResult == "success" ? $"tested {form.TestAttempts} time(s), last test succeeded"
                : $"tested {form.TestAttempts} time(s), last test failed";

            var remains = new JArray();
            string summary;
            if (!saved)
            {
                remains.Add(existingProfile != null
                    ? $"Nothing was written; profile '{existingProfile}' keeps its previous settings."
                    : "Nothing was written and no profile was created.");
                summary = $"The dialog closed without saving: you {testText} and {closedText}.";
            }
            else
            {
                if (!tested) remains.Add("The repository/remote was not tested in the dialog.");
                else if (form.LastTestResult == "failed") remains.Add("Last test FAILED: " + form.LastTestMessage);
                else if (!form.LastTestMatchesFinalSettings) remains.Add("Settings changed after the last successful test.");
                try
                {
                    var sum = ProfileStore.ToSummary(ProfileStore.Load(form.SavedProfileName));
                    if (sum.Auth == "git credential manager") remains.Add("No GitHub login: pushes rely on Git Credential Manager. Use github_login or the dialog's Sign in button.");
                }
                catch { }
                string changeText = changes.Count == 0 ? "changed nothing" : "changed " + string.Join(", ", changes);
                summary = $"You {changeText}, {testText}, and saved profile '{form.SavedProfileName}'.";
                if (remains.Count > 0) summary += " Note: " + remains[0];
            }

            return JObject.FromObject(new
            {
                closed_by = form.ClosedBy,
                close_reason = form.CloseReasonRaw,
                profile_saved = saved,
                save_attempts = form.SaveAttempts,
                last_save_error = form.LastSaveError,
                test = new { clicked = tested, attempts = form.TestAttempts, last_result = form.LastTestResult, last_message = form.LastTestMessage, tested_final_settings = tested ? (bool?)form.LastTestMatchesFinalSettings : null },
                github_login = new { state = login, signed_in_as = form.SignedInAs, sign_in_result = form.SignInResult },
                changes,
                remains,
                summary
            });
        }
    }

    public static class ProfileManager
    {
        public static ProfileDraft ParseDraft(JObject a)
        {
            if (a == null) return new ProfileDraft();
            return new ProfileDraft
            {
                ProfileName = a["profile"]?.Value<string>(),
                RepoPath = a["repo_path"]?.Value<string>(),
                Remote = a["remote"]?.Value<string>(),
                Branch = a["branch"]?.Value<string>(),
                AuthorName = a["author_name"]?.Value<string>(),
                AuthorEmail = a["author_email"]?.Value<string>(),
                GithubUsername = a["github_username"]?.Value<string>(),
                Token = a["token"]?.Value<string>()
            };
        }

        public static object CreateHeadless(ProfileDraft d, bool overwrite, bool test)
        {
            if (string.IsNullOrWhiteSpace(d.ProfileName)) throw new ArgumentException("'profile' is required when show_ui is false.");
            if (string.IsNullOrWhiteSpace(d.RepoPath)) throw new ArgumentException("'repo_path' is required when show_ui is false.");
            if (!Directory.Exists(d.RepoPath)) throw new ArgumentException($"repo_path not found: {d.RepoPath}");

            string name = ProfileStore.SanitizeProfileName(d.ProfileName);
            if (ProfileStore.Exists(name) && !overwrite)
                throw new InvalidOperationException($"Profile '{name}' already exists. Use git_edit_profile, or pass overwrite=true.");

            var cfg = new GitProfileConfig
            {
                ProfileName = name,
                RepoPath = Path.GetFullPath(d.RepoPath),
                Remote = string.IsNullOrWhiteSpace(d.Remote) ? "origin" : d.Remote.Trim(),
                Branch = Clean(d.Branch),
                AuthorName = Clean(d.AuthorName),
                AuthorEmail = Clean(d.AuthorEmail),
                GithubUsername = Clean(d.GithubUsername),
                TokenEncrypted = ProfileStore.Protect(Clean(d.Token))
            };

            GitOperations.EnsureRepo(new RepoContext { RepoPath = cfg.RepoPath });
            string testResult = test ? TestRemote(cfg) : null;
            ProfileStore.Save(cfg);
            return Saved(cfg.ProfileName, "headless", testResult);
        }

        public static object EditHeadless(string profile, ProfileDraft d, bool test)
        {
            var cfg = ProfileStore.Load(profile);
            bool connChanged = false;
            if (d.RepoPath != null)
            {
                if (!Directory.Exists(d.RepoPath)) throw new ArgumentException($"repo_path not found: {d.RepoPath}");
                cfg.RepoPath = Path.GetFullPath(d.RepoPath); connChanged = true;
            }
            if (d.Remote != null) { cfg.Remote = string.IsNullOrWhiteSpace(d.Remote) ? "origin" : d.Remote.Trim(); connChanged = true; }
            if (d.Branch != null) cfg.Branch = Clean(d.Branch);
            if (d.AuthorName != null) cfg.AuthorName = Clean(d.AuthorName);
            if (d.AuthorEmail != null) cfg.AuthorEmail = Clean(d.AuthorEmail);
            if (d.GithubUsername != null) cfg.GithubUsername = Clean(d.GithubUsername);
            if (d.Token != null)
            {
                cfg.TokenEncrypted = ProfileStore.Protect(Clean(d.Token));
                cfg.GithubLogin = null;
                connChanged = true;
            }

            string testResult = test && connChanged ? TestRemote(cfg) : null;
            ProfileStore.Save(cfg);
            return Saved(cfg.ProfileName, "headless", testResult);
        }

        /// <summary>git ls-remote with the credentials the profile would use. Throws on failure.</summary>
        private static string TestRemote(GitProfileConfig cfg)
        {
            var ctx = new RepoContext
            {
                RepoPath = cfg.RepoPath,
                Remote = cfg.Remote ?? "origin",
                GithubUsername = cfg.GithubUsername,
                Token = ProfileStore.TryUnprotect(cfg.TokenEncrypted) ?? GithubAuth.AccountToken()
            };
            var r = GitRunner.Run(ctx, 60, "ls-remote", "--heads", ctx.Remote);
            if (!r.Ok) throw new InvalidOperationException($"Remote test failed (nothing saved): {r.Combined}. Pass test_connection=false to save anyway.");
            return "remote reachable and authorized";
        }

        public static string BuildUiResponse(DialogResult result, string savedName, JObject info, string profileForCancel)
        {
            JObject resp = result == DialogResult.OK && !string.IsNullOrEmpty(savedName)
                ? JObject.FromObject(Saved(savedName, "ui", null))
                : new JObject { ["status"] = "cancelled", ["mode"] = "ui", ["profile"] = profileForCancel };
            if (info != null)
            {
                resp["dialog_result"] = info;
                resp["summary"] = info["summary"]?.DeepClone();
            }
            return resp.ToString(Formatting.Indented);
        }

        public static object Saved(string profile, string mode, string test)
        {
            var cfg = ProfileStore.Load(profile);
            return new { status = "saved", mode, test, profile = ProfileStore.ToSummary(cfg) };
        }

        private static string Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    public class ListProfilesTool : ITool
    {
        public string Name => "git_list_profiles";
        public string Description => "List all saved repo profiles: repo path (and whether it exists), remote, branch, author, and which GitHub credentials each uses (own login, default account, or Git Credential Manager). Tokens are never returned.";
        public ToolParamList Params => new ToolParamList();
        public ToolResult Execute(JObject args) => ToolResult.Success(JsonConvert.SerializeObject(ProfileStore.ListPublicSummaries(), Formatting.Indented));
    }

    public class CreateProfileTool : ITool
    {
        public string Name => "git_create_profile";
        public string Description => "Create a repo profile. UI mode (show_ui=true) opens a WinForms dialog, pre-filled with any supplied fields, where the user can browse for the folder, test the remote and 'Sign in with GitHub' for this profile; the call blocks until the dialog closes and returns dialog_result (closed_by, profile_saved, test, github_login, changes, remains, summary). Relay dialog_result.summary and remains to the user in simple words. Headless mode (show_ui=false) validates the repo, optionally tests the remote, and saves directly. Tokens are DPAPI-encrypted and never echoed.";
        public ToolParamList Params => new ToolParamList()
            .Bool("show_ui", "true = open the dialog; false = save headlessly. If omitted: false when profile and repo_path are both given, otherwise true.")
            .String("profile", "Profile name (e.g. 'mysite'). Required when show_ui=false.")
            .String("repo_path", "Absolute path to the local Git working tree. Required when show_ui=false.")
            .String("remote", "Remote name.", defaultValue: "origin")
            .String("branch", "Default branch to push/pull. Empty = whatever is checked out.")
            .String("author_name", "Commit author name (default: from the GitHub login, else git config).")
            .String("author_email", "Commit author email.")
            .String("github_username", "GitHub username paired with a pasted token.")
            .String("token", "GitHub personal access token for this profile only. Prefer github_login with profile=... instead.")
            .Bool("test_connection", "When show_ui=false, run 'git ls-remote' with the profile's credentials before saving.", defaultValue: true)
            .Bool("overwrite", "When show_ui=false, replace an existing profile of the same name.", defaultValue: false);

        public ToolResult Execute(JObject a)
        {
            var d = ProfileManager.ParseDraft(a);
            bool showUi = a["show_ui"] != null ? a.Value<bool>("show_ui")
                : string.IsNullOrWhiteSpace(d.ProfileName) || string.IsNullOrWhiteSpace(d.RepoPath);

            if (showUi)
            {
                var (result, saved, info) = UiRunner.ShowProfileDialog(null, d);
                return ToolResult.Success(ProfileManager.BuildUiResponse(result, saved, info, null));
            }
            var r = ProfileManager.CreateHeadless(d, a.Value<bool?>("overwrite") ?? false, a.Value<bool?>("test_connection") ?? true);
            return ToolResult.Success(JsonConvert.SerializeObject(r, Formatting.Indented));
        }
    }

    public class EditProfileTool : ITool
    {
        public string Name => "git_edit_profile";
        public string Description => "Edit an existing repo profile. UI mode (show_ui=true) opens the WinForms dialog loaded with the current settings plus any overrides (including 'Sign in with GitHub' / 'Remove login' for this profile) and returns dialog_result like git_create_profile. Headless mode updates only the supplied fields; pass token=\"\" to remove a profile's own token.";
        public ToolParamList Params => new ToolParamList()
            .String("profile", "Name of the profile to edit.", required: true)
            .Bool("show_ui", "true = open the dialog; false = apply headlessly. If omitted: false when at least one field is supplied, otherwise true.")
            .String("repo_path", "New repository path.")
            .String("remote", "Remote name.")
            .String("branch", "Default branch (\"\" = current branch).")
            .String("author_name", "Commit author name.")
            .String("author_email", "Commit author email.")
            .String("github_username", "GitHub username paired with a pasted token.")
            .String("token", "New personal access token for this profile (\"\" to clear).")
            .Bool("test_connection", "When show_ui=false and repo/remote/token changed, test the remote before saving.", defaultValue: true);

        public ToolResult Execute(JObject a)
        {
            string name = ProfileStore.SanitizeProfileName(a.Value<string>("profile"));
            if (!ProfileStore.Exists(name)) return ToolResult.Error("NOT_FOUND", $"Profile '{name}' does not exist.");

            var d = ProfileManager.ParseDraft(a);
            bool showUi = a["show_ui"] != null ? a.Value<bool>("show_ui") : !d.HasAnyEditField;
            if (showUi)
            {
                var (result, saved, info) = UiRunner.ShowProfileDialog(name, d);
                return ToolResult.Success(ProfileManager.BuildUiResponse(result, saved, info, name));
            }
            var r = ProfileManager.EditHeadless(name, d, a.Value<bool?>("test_connection") ?? true);
            return ToolResult.Success(JsonConvert.SerializeObject(r, Formatting.Indented));
        }
    }

    public class DeleteProfileTool : ITool
    {
        public string Name => "git_delete_profile";
        public string Description => "Delete a saved profile (and its own stored login). The repository itself is not touched. Confirm with the user first.";
        public ToolParamList Params => new ToolParamList().String("profile", "Profile name.", required: true);

        public ToolResult Execute(JObject a)
        {
            string name = a.Value<string>("profile");
            ProfileStore.Delete(name);
            return ToolResult.Success($"Profile '{name}' deleted.");
        }
    }
}
