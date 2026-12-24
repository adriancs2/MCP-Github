using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MCP_Github.Git
{
    public class StatusReport
    {
        [JsonProperty("repo_path")] public string RepoPath { get; set; }
        [JsonProperty("branch")] public string Branch { get; set; }
        [JsonProperty("upstream")] public string Upstream { get; set; }
        [JsonProperty("ahead")] public int Ahead { get; set; }
        [JsonProperty("behind")] public int Behind { get; set; }
        [JsonProperty("clean")] public bool Clean { get; set; }
        [JsonProperty("staged")] public List<string> Staged { get; set; } = new List<string>();
        [JsonProperty("modified")] public List<string> Modified { get; set; } = new List<string>();
        [JsonProperty("untracked")] public List<string> Untracked { get; set; } = new List<string>();
        [JsonProperty("conflicted")] public List<string> Conflicted { get; set; } = new List<string>();
    }

    public class OpReport
    {
        [JsonProperty("success")] public bool Success { get; set; } = true;
        [JsonProperty("repo_path")] public string RepoPath { get; set; }
        [JsonProperty("branch", NullValueHandling = NullValueHandling.Ignore)] public string Branch { get; set; }
        [JsonProperty("steps")] public List<StepResult> Steps { get; set; } = new List<StepResult>();
        [JsonProperty("commit", NullValueHandling = NullValueHandling.Ignore)] public string Commit { get; set; }
        [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)] public string Message { get; set; }
    }

    public class StepResult
    {
        [JsonProperty("command")] public string Command { get; set; }
        [JsonProperty("exit_code")] public int ExitCode { get; set; }
        [JsonProperty("output")] public string Output { get; set; }
    }

    public static class GitOperations
    {
        public const int DefaultTimeout = 300;

        private static StepResult Step(GitResult r) => new StepResult { Command = r.Command, ExitCode = r.ExitCode, Output = r.Combined };

        public static void EnsureRepo(RepoContext ctx)
        {
            var r = GitRunner.Run(ctx, 30, "rev-parse", "--is-inside-work-tree");
            if (!r.Ok || r.StdOut.Trim() != "true")
                throw new ArgumentException($"'{ctx.RepoPath}' is not a Git working tree. {r.Combined}");
        }

        public static string CurrentBranch(RepoContext ctx)
        {
            var r = GitRunner.Run(ctx, 30, "symbolic-ref", "--short", "-q", "HEAD");
            if (!r.Ok || string.IsNullOrWhiteSpace(r.StdOut))
                throw new InvalidOperationException("HEAD is detached; check out a branch first.");
            return r.StdOut.Trim();
        }

        private static string TargetBranch(RepoContext ctx, string branchArg)
        {
            if (!string.IsNullOrWhiteSpace(branchArg)) return branchArg.Trim();
            if (!string.IsNullOrWhiteSpace(ctx.Branch)) return ctx.Branch.Trim();
            return CurrentBranch(ctx);
        }

        /// <summary>
        /// Turn an existing folder into a repository and optionally add a remote. Safe to repeat:
        /// an existing repository keeps its branch, and an existing remote is never repointed.
        /// </summary>
        public static OpReport Init(RepoContext ctx, string branchArg, string remoteUrl)
        {
            string branch = !string.IsNullOrWhiteSpace(branchArg) ? branchArg.Trim()
                : !string.IsNullOrWhiteSpace(ctx.Branch) ? ctx.Branch.Trim() : "main";
            string url = string.IsNullOrWhiteSpace(remoteUrl) ? null : remoteUrl.Trim();
            if (url != null && Regex.IsMatch(url, @"^https?://[^/]*@", RegexOptions.IgnoreCase))
                throw new ArgumentException("remote_url must not contain credentials (they would be saved in .git/config). Use github_login instead.");

            var rep = new OpReport { RepoPath = ctx.RepoPath };

            // --show-prefix is empty at the top of a working tree, and "sub/dir/" below it.
            var probe = GitRunner.Run(ctx, 30, "rev-parse", "--show-prefix");
            if (probe.Ok && probe.StdOut.Trim().Length > 0)
                throw new ArgumentException($"'{ctx.RepoPath}' is already inside another Git repository (as '{probe.StdOut.Trim()}'). Not creating a nested repository.");
            if (!probe.Ok && !probe.Combined.Contains("not a git repository"))
                throw new InvalidOperationException($"Could not check '{ctx.RepoPath}': {probe.Combined}");

            if (probe.Ok)
                rep.Message = "Already a Git repository; left as is.";
            else
            {
                var init = GitRunner.Run(ctx, 60, "init", "-b", branch);
                rep.Steps.Add(Step(init));
                if (!init.Ok)
                {
                    rep.Success = false;
                    rep.Message = "git init failed.";
                    return rep;
                }
                rep.Message = $"Initialized repository on branch {branch}.";
            }
            rep.Branch = TryBranch(ctx);

            if (url == null) return rep;

            var existing = GitRunner.Run(ctx, 30, "config", "--get", $"remote.{ctx.Remote}.url");
            if (existing.Ok)
            {
                string current = existing.StdOut.Trim();
                if (current == url)
                    rep.Message += $" Remote {ctx.Remote} is already set to this URL.";
                else
                {
                    rep.Success = false;
                    rep.Message += $" Remote {ctx.Remote} already points to a different URL and was not changed.";
                }
                return rep;
            }

            var add = GitRunner.Run(ctx, 30, "remote", "add", "--", ctx.Remote, url);
            rep.Steps.Add(Step(add));
            rep.Success = add.Ok;
            rep.Message += add.Ok ? $" Added remote {ctx.Remote}." : $" Adding remote {ctx.Remote} failed.";
            return rep;
        }

        public static StatusReport Status(RepoContext ctx)
        {
            EnsureRepo(ctx);
            var r = GitRunner.RunChecked(ctx, 60, "status", "--porcelain=v1", "-b", "-uall");
            var rep = new StatusReport { RepoPath = ctx.RepoPath };

            foreach (string line in r.StdOut.Split('\n').Select(l => l.TrimEnd('\r')))
            {
                if (line.Length < 3) continue;
                if (line.StartsWith("## "))
                {
                    string head = line.Substring(3);
                    var m = Regex.Match(head, @"^(?<b>.+?)(\.\.\.(?<u>\S+))?( \[(?<t>[^\]]+)\])?$");
                    rep.Branch = m.Groups["b"].Value;
                    rep.Upstream = m.Groups["u"].Success ? m.Groups["u"].Value : null;
                    var a = Regex.Match(head, @"ahead (\d+)"); if (a.Success) rep.Ahead = int.Parse(a.Groups[1].Value);
                    var b = Regex.Match(head, @"behind (\d+)"); if (b.Success) rep.Behind = int.Parse(b.Groups[1].Value);
                    continue;
                }

                char x = line[0], y = line[1];
                string path = line.Substring(3);
                if (x == '?' && y == '?') rep.Untracked.Add(path);
                else if (x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D')) rep.Conflicted.Add(path);
                else
                {
                    if (x != ' ') rep.Staged.Add(x + " " + path);
                    if (y != ' ') rep.Modified.Add(y + " " + path);
                }
            }
            rep.Clean = rep.Staged.Count + rep.Modified.Count + rep.Untracked.Count + rep.Conflicted.Count == 0;
            return rep;
        }

        /// <summary>Stage (all, or the given paths) and commit. Returns success=false with a message if nothing to commit.</summary>
        public static OpReport Commit(RepoContext ctx, string message, IList<string> paths, bool allowEmpty, OpReport rep = null)
        {
            if (string.IsNullOrWhiteSpace(message))
                throw new ArgumentException("Commit message is required.");

            EnsureRepo(ctx);
            rep = rep ?? new OpReport { RepoPath = ctx.RepoPath };

            var addArgs = new List<string> { "add" };
            if (paths != null && paths.Count > 0) { addArgs.Add("-A"); addArgs.Add("--"); addArgs.AddRange(paths); }
            else addArgs.Add("-A");
            var add = GitRunner.Run(ctx, 120, addArgs);
            rep.Steps.Add(Step(add));
            if (!add.Ok) throw new InvalidOperationException($"git add failed: {add.Combined}");

            var diff = GitRunner.Run(ctx, 60, "diff", "--cached", "--quiet");
            if (diff.ExitCode == 0 && !allowEmpty)
            {
                rep.Message = "Nothing to commit (working tree clean or no changes in the given paths).";
                rep.Branch = TryBranch(ctx);
                return rep;
            }

            var commitArgs = new List<string> { "commit", "-m", message };
            if (allowEmpty) commitArgs.Add("--allow-empty");
            var commit = GitRunner.Run(ctx, 120, commitArgs);
            rep.Steps.Add(Step(commit));
            if (!commit.Ok)
            {
                rep.Success = false;
                rep.Message = "Commit failed. If git reports missing identity, set author_name/author_email on the profile.";
                return rep;
            }

            rep.Commit = GitRunner.RunChecked(ctx, 30, "rev-parse", "--short", "HEAD").StdOut.Trim();
            rep.Branch = TryBranch(ctx);
            rep.Message = $"Committed {rep.Commit}.";
            return rep;
        }

        public static OpReport Push(RepoContext ctx, string branchArg, bool setUpstream, bool forceWithLease, bool tags, OpReport rep = null)
        {
            EnsureRepo(ctx);
            rep = rep ?? new OpReport { RepoPath = ctx.RepoPath };
            string branch = TargetBranch(ctx, branchArg);
            rep.Branch = branch;

            var args = new List<string> { "push" };
            if (setUpstream) args.Add("-u");
            if (forceWithLease) args.Add("--force-with-lease");
            if (tags) args.Add("--follow-tags");
            args.Add(ctx.Remote);
            args.Add(branch);

            var r = GitRunner.Run(ctx, DefaultTimeout, args);
            rep.Steps.Add(Step(r));
            if (!r.Ok)
            {
                rep.Success = false;
                rep.Message = Hint(r.Combined, "Push failed.");
            }
            else rep.Message = rep.Message == null ? $"Pushed {branch} to {ctx.Remote}." : rep.Message + $" Pushed {branch} to {ctx.Remote}.";
            return rep;
        }

        public static OpReport Pull(RepoContext ctx, string branchArg, string mode, OpReport rep = null)
        {
            EnsureRepo(ctx);
            rep = rep ?? new OpReport { RepoPath = ctx.RepoPath };
            string branch = TargetBranch(ctx, branchArg);
            rep.Branch = branch;

            var args = new List<string> { "pull" };
            switch ((mode ?? "rebase").ToLowerInvariant())
            {
                case "merge": args.Add("--no-rebase"); break;
                case "ff-only": args.Add("--ff-only"); break;
                default: args.Add("--rebase"); args.Add("--autostash"); break;
            }
            args.Add(ctx.Remote);
            args.Add(branch);

            var r = GitRunner.Run(ctx, DefaultTimeout, args);
            rep.Steps.Add(Step(r));
            if (!r.Ok)
            {
                rep.Success = false;
                rep.Message = Hint(r.Combined, "Pull failed.");
            }
            else rep.Message = $"Pulled {ctx.Remote}/{branch} ({mode ?? "rebase"}).";
            return rep;
        }

        /// <summary>Commit local changes (if any), pull --rebase, then push.</summary>
        public static OpReport Sync(RepoContext ctx, string message, IList<string> paths, string branchArg)
        {
            var rep = new OpReport { RepoPath = ctx.RepoPath };
            if (!string.IsNullOrWhiteSpace(message))
            {
                Commit(ctx, message, paths, false, rep);
                if (!rep.Success) return rep;
            }
            string committed = rep.Commit;

            Pull(ctx, branchArg, "rebase", rep);
            if (!rep.Success) return rep;

            Push(ctx, branchArg, true, false, false, rep);
            if (rep.Success)
            {
                rep.Commit = committed ?? GitRunner.RunChecked(ctx, 30, "rev-parse", "--short", "HEAD").StdOut.Trim();
                rep.Message = (committed != null ? $"Committed {committed}, " : "No new commit, ") + $"rebased on {ctx.Remote}/{rep.Branch} and pushed.";
            }
            return rep;
        }

        public static List<object> Log(RepoContext ctx, int count)
        {
            EnsureRepo(ctx);
            const char sep = '\u001f';
            var r = GitRunner.RunChecked(ctx, 60, "log", "-n", Math.Max(1, Math.Min(count, 200)).ToString(),
                "--date=iso-strict", "--pretty=format:%h%x1f%an%x1f%ad%x1f%s");
            return r.StdOut.Split('\n').Where(l => l.Length > 0).Select(l =>
            {
                var p = l.TrimEnd('\r').Split(sep);
                return (object)new { hash = p[0], author = p.ElementAtOrDefault(1), date = p.ElementAtOrDefault(2), subject = p.ElementAtOrDefault(3) };
            }).ToList();
        }

        public static string Diff(RepoContext ctx, bool staged, IList<string> paths, int maxChars)
        {
            EnsureRepo(ctx);
            var args = new List<string> { "diff" };
            if (staged) args.Add("--cached");
            if (paths != null && paths.Count > 0) { args.Add("--"); args.AddRange(paths); }
            string text = GitRunner.RunChecked(ctx, 60, args.ToArray()).StdOut;
            if (text.Length == 0) return "(no differences)";
            return text.Length > maxChars ? text.Substring(0, maxChars) + $"\n... [truncated, {text.Length} chars total]" : text;
        }

        private static string TryBranch(RepoContext ctx) => CurrentBranchOrNull(ctx);

        public static string CurrentBranchOrNull(RepoContext ctx)
        {
            try { return CurrentBranch(ctx); } catch { return null; }
        }

        private static string Hint(string output, string prefix)
        {
            string o = output ?? "";
            if (o.Contains("Authentication failed") || o.Contains("could not read Username") || o.Contains("403"))
                return prefix + " Authentication failed: run github_login to sign in (or set a token on the profile with git_edit_profile).";
            if (o.Contains("rejected") && (o.Contains("fetch first") || o.Contains("non-fast-forward")))
                return prefix + " Remote has commits you don't have: run git_pull first (or git_sync).";
            if (o.Contains("CONFLICT") || o.Contains("could not apply"))
                return prefix + " Merge/rebase conflict: resolve the conflicted files, then run 'git rebase --continue' (or '--abort') manually.";
            return prefix;
        }
    }
}
