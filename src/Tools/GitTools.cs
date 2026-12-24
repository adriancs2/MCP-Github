using MCP_Github.Core;
using MCP_Github.Git;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Linq;

namespace MCP_Github.Tools
{
    internal static class Args
    {
        public static ToolParamList Repo(this ToolParamList p) => p
            .String("profile", "Saved repo profile name (see git_list_profiles). Either this or repo_path is required.")
            .String("repo_path", "Absolute path to a local Git working tree. Overrides the profile's repo_path if both are given.");

        public static RepoContext Ctx(JObject a) => ProfileStore.Resolve(a.Value<string>("profile"), a.Value<string>("repo_path"));

        public static List<string> Paths(JObject a)
        {
            var arr = a["paths"] as JArray;
            return arr?.Select(t => t.Value<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        }

        public static ToolResult Json(object o) => ToolResult.Success(JsonConvert.SerializeObject(o, Formatting.Indented));

        public static ToolResult Report(OpReport r)
        {
            string json = JsonConvert.SerializeObject(r, Formatting.Indented);
            return r.Success ? ToolResult.Success(json) : ToolResult.Error("GIT_FAILED", json);
        }
    }

    public class InitTool : ITool
    {
        public string Name => "git_init";
        public string Description => "Turn an existing local folder into a Git repository and optionally add its remote. Does not commit or push, and does not create the repository on GitHub. Safe to repeat: an existing repository keeps its branch, and an existing remote is never changed to a different URL. Refuses to create a repository nested inside another one.";
        public ToolParamList Params => new ToolParamList()
            .String("repo_path", "Absolute path to the existing folder to initialize.", required: true)
            .String("branch", "Name of the initial branch.", defaultValue: "main")
            .String("remote_url", "Remote URL to add, e.g. https://github.com/owner/repo.git. Must not contain credentials. Omit to add no remote.")
            .String("remote", "Remote name.", defaultValue: "origin");

        public ToolResult Execute(JObject args)
        {
            var ctx = ProfileStore.Resolve(null, args.Value<string>("repo_path"));
            string remote = args.Value<string>("remote");
            if (!string.IsNullOrWhiteSpace(remote)) ctx.Remote = remote.Trim();
            return Args.Report(GitOperations.Init(ctx, args.Value<string>("branch"), args.Value<string>("remote_url")));
        }
    }

    public class StatusTool : ITool
    {
        public string Name => "git_status";
        public string Description => "Show the current branch, upstream, ahead/behind counts and staged/modified/untracked/conflicted files of a local repository.";
        public ToolParamList Params => new ToolParamList().Repo();
        public ToolResult Execute(JObject args) => Args.Json(GitOperations.Status(Args.Ctx(args)));
    }

    public class CommitTool : ITool
    {
        public string Name => "git_commit";
        public string Description => "Stage changes and create a commit. Stages ALL changes (git add -A) unless 'paths' is given, in which case only those files/folders are staged. Does not push. Returns 'Nothing to commit' when there are no changes.";
        public ToolParamList Params => new ToolParamList().Repo()
            .String("message", "Commit message.", required: true)
            .Array("paths", "Optional files/folders (relative to the repo root) to stage instead of everything.")
            .Bool("allow_empty", "Create the commit even if nothing changed.", defaultValue: false);

        public ToolResult Execute(JObject args) => Args.Report(GitOperations.Commit(Args.Ctx(args),
            args.Value<string>("message"), Args.Paths(args), args.Value<bool?>("allow_empty") ?? false));
    }

    public class PushTool : ITool
    {
        public string Name => "git_push";
        public string Description => "Push a branch to the remote (default: the profile's branch, else the current branch). Sets upstream (-u) by default. Never force-pushes unless force_with_lease=true.";
        public ToolParamList Params => new ToolParamList().Repo()
            .String("branch", "Branch to push. Defaults to the profile's branch or the current branch.")
            .Bool("set_upstream", "Pass -u to track the remote branch.", defaultValue: true)
            .Bool("force_with_lease", "Overwrite the remote branch if it hasn't moved since your last fetch. Only use when the user explicitly asks.", defaultValue: false)
            .Bool("follow_tags", "Also push annotated tags reachable from the pushed commits.", defaultValue: false);

        public ToolResult Execute(JObject args) => Args.Report(GitOperations.Push(Args.Ctx(args),
            args.Value<string>("branch"),
            args.Value<bool?>("set_upstream") ?? true,
            args.Value<bool?>("force_with_lease") ?? false,
            args.Value<bool?>("follow_tags") ?? false));
    }

    public class PullTool : ITool
    {
        public string Name => "git_pull";
        public string Description => "Pull a branch from the remote into the local repository. Default mode 'rebase' (with --autostash so uncommitted local changes are preserved); 'merge' creates a merge commit; 'ff-only' refuses unless it can fast-forward.";
        public ToolParamList Params => new ToolParamList().Repo()
            .String("branch", "Remote branch to pull. Defaults to the profile's branch or the current branch.")
            .StringEnum("mode", "How to integrate remote changes.", new[] { "rebase", "merge", "ff-only" }, defaultValue: "rebase");

        public ToolResult Execute(JObject args) => Args.Report(GitOperations.Pull(Args.Ctx(args),
            args.Value<string>("branch"), args.Value<string>("mode") ?? "rebase"));
    }

    public class SyncTool : ITool
    {
        public string Name => "git_sync";
        public string Description => "One-shot: commit local changes (if 'message' is given and there are changes), pull --rebase from the remote, then push. Stops at the first failing step and reports it (e.g. a rebase conflict).";
        public ToolParamList Params => new ToolParamList().Repo()
            .String("message", "Commit message. Omit to only pull and push existing commits.")
            .Array("paths", "Optional files/folders to stage instead of everything.")
            .String("branch", "Branch to sync. Defaults to the profile's branch or the current branch.");

        public ToolResult Execute(JObject args) => Args.Report(GitOperations.Sync(Args.Ctx(args),
            args.Value<string>("message"), Args.Paths(args), args.Value<string>("branch")));
    }

    public class LogTool : ITool
    {
        public string Name => "git_log";
        public string Description => "List recent commits (short hash, author, ISO date, subject) on the current branch.";
        public ToolParamList Params => new ToolParamList().Repo()
            .Int("count", "Number of commits (1-200).", defaultValue: 10);

        public ToolResult Execute(JObject args) => Args.Json(GitOperations.Log(Args.Ctx(args), args.Value<int?>("count") ?? 10));
    }

    public class DiffTool : ITool
    {
        public string Name => "git_diff";
        public string Description => "Show the unified diff of uncommitted changes (working tree vs index, or staged=true for index vs HEAD). Useful for writing a commit message.";
        public ToolParamList Params => new ToolParamList().Repo()
            .Bool("staged", "Show staged changes instead of unstaged.", defaultValue: false)
            .Array("paths", "Optional files/folders to limit the diff to.")
            .Int("max_chars", "Truncate output after this many characters.", defaultValue: 40000);

        public ToolResult Execute(JObject args) => ToolResult.Success(GitOperations.Diff(Args.Ctx(args),
            args.Value<bool?>("staged") ?? false, Args.Paths(args), args.Value<int?>("max_chars") ?? 40000));
    }
}
