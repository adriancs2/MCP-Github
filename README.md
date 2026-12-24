# mcp-github

A lightweight **.NET Framework 4.8** MCP (Model Context Protocol) server + WinForms profile manager that lets an AI assistant **commit, push and pull** your local Git repositories, with built-in **GitHub sign-in** and **multi-account, multi-repo profiles**.

## Why `mcp-github`?

- **Zero Token Exposure to AI**: Sign in through GitHub's own **device flow** (you type a short code on github.com); the token goes straight from GitHub to `mcp-github` and is stored encrypted with **Windows DPAPI** (`ProtectedData`, CurrentUser scope). The AI only ever references a profile name.
- **Token Never Touches Your Repo**: Credentials are injected per command through `GIT_CONFIG_*` environment variables: never written to `.git/config`, never embedded in a remote URL, never on the command line.
- **Multi-Profile, Multi-Account**: Each repo gets a named profile (folder, remote, branch, author). A profile can have its **own GitHub login**, or fall back to the **default account**, or to Git Credential Manager, so work and personal repos can push as different users.
- **One-Shot `git_sync`**: Commit -> `pull --rebase` -> push in a single call, stopping at the first failing step with a plain-English hint (auth failure, remote ahead, rebase conflict).
- **Never Hangs on a Prompt**: Git runs with `GIT_TERMINAL_PROMPT=0` and no editor, so a missing credential returns an error instead of freezing the AI session.
- **No Git Install Required if You Have GitHub Desktop**: `git.exe` is auto-detected from `MCP_GIT_PATH`, `PATH`, `Program Files\Git`, or **GitHub Desktop's bundled Git**.
- **Safe by Default**: Never force-pushes unless `force_with_lease` is explicitly requested.

---

## Profile Folder Layout

```text
profiles/
  github_oauth.json        # Your OAuth App Client ID (not a secret)
  github_account.json      # Default GitHub account + DPAPI-encrypted token
  {profile_name}/
    git_config.json        # Repo path, remote, branch, author + optional own DPAPI-encrypted token
```

The `profiles` folder lives next to `mcp-github.exe`.

---

## One-Time GitHub Sign-In Setup

GitHub's device flow needs an OAuth App Client ID (free, no client secret is used):

1. Open https://github.com/settings/applications/new
2. Any name (e.g. `mcp-github`), homepage and callback URL `http://localhost`
3. Tick **Enable Device Flow**, click **Register application**, copy the **Client ID**
4. Sign in:

```powershell
mcp-github.exe --login --client-id Ov23liXXXXXXXXXXXXXX
```

Your browser opens github.com/login/device; enter the code shown and click **Authorize**. The Client ID is remembered, so later logins are just `mcp-github.exe --login` (or `github_login` from the AI).

---

## MCP Tools

| Tool | Description |
| :--- | :--- |
| `git_create_profile` | Creates a repo profile. `show_ui: true` opens the WinForms editor (Browse, **Test**, **Sign in with GitHub**); `show_ui: false` validates the repo, tests the remote with `git ls-remote`, and saves headlessly. |
| `git_edit_profile` | Edits a profile via the WinForms editor or a headless partial update. `token: ""` removes a profile's own token. |
| `git_list_profiles` | Lists profiles with repo path, remote, branch, author and **which credentials each uses** (own login / default account / Git Credential Manager). Tokens are never returned. |
| `git_delete_profile` | Deletes a profile and its own stored login. The repository is not touched. |
| `git_init` | Turns an existing folder (`repo_path`) into a repository on `branch` (default `main`) and optionally adds `remote_url`. Never repoints an existing remote or nests repositories. |
| `git_status` | Branch, upstream, ahead/behind counts, and staged / modified / untracked / conflicted files. |
| `git_commit` | Stages all changes (or only `paths`) and commits. Returns "Nothing to commit" when clean. |
| `git_push` | Pushes the profile's (or current) branch, setting upstream by default. `force_with_lease` only on request. |
| `git_pull` | Pulls with `rebase` (default, with `--autostash`), `merge` or `ff-only`. |
| `git_sync` | Commit (if a message is given) -> `pull --rebase` -> push, in one call. |
| `git_log` | Recent commits: short hash, author, ISO date, subject. |
| `git_diff` | Unified diff of unstaged (or `staged: true`) changes, truncated at `max_chars`. |
| `github_login` | Starts device-flow sign-in for the **default account** or for one `profile`; returns the user code and opens the browser. |
| `github_login_status` | Reports `waiting_for_user`, `signed_in`, `failed`, `expired` or `signed_out`. |
| `github_whoami` | Verifies against the GitHub API which account a profile will push as. |
| `github_logout` | Deletes the default account's or a profile's stored token. |

Every git tool accepts either `profile` (saved profile name) or `repo_path` (absolute path to a working tree).

---

## Connecting it to your AI client

`mcp-github` is a standard **stdio** MCP server: the client starts
`mcp-github.exe` and talks to it over standard input and output. Point your client
at the full path of the executable.

**Claude Desktop** (including its Code tab) - add this to `claude_desktop_config.json`, then restart
Claude Desktop. The easiest way to open the file is Settings -> Developer -> Edit Config. With the
current Windows installer it is at
`%USERPROFILE%\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\claude_desktop_config.json`
(older installs: `%APPDATA%\Claude\claude_desktop_config.json`).

```json
{
  "mcpServers": {
    "mcp-github": {
      "command": "C:\\tools\\mcp-github\\mcp-github.exe"
    }
  }
}
```

**Claude Code**

```bash
claude mcp add mcp-github -- "C:\tools\mcp-github\mcp-github.exe"
```

**Google Gemini Antigravity** - add this to `%USERPROFILE%\.gemini\config\mcp_config.json`
(create the file if it does not exist), then restart Antigravity:

```json
{
  "mcpServers": {
    "mcp-github": {
      "command": "C:\\tools\\mcp-github\\mcp-github.exe",
      "args": []
    }
  }
}
```

If the file already lists other servers, add the `"mcp-github"` entry inside the
existing `"mcpServers"` object rather than adding a second one.

**Any other MCP client** - register a stdio server whose command is the path to
`mcp-github.exe`. It takes no arguments. Optional environment variables:
`MCP_GIT_PATH` (full path to `git.exe`) and `MCP_GITHUB_CLIENT_ID`.

---

## Standalone CLI / UI

```powershell
# Sign in (default account, or give one profile its own account)
mcp-github.exe --login --client-id Ov23liXXXXXXXXXXXXXX
mcp-github.exe --login work
mcp-github.exe --whoami work
mcp-github.exe --logout work

# Open the WinForms profile editor (blank, or edit an existing profile)
mcp-github.exe --ui
mcp-github.exe --ui mysite

# Create or edit a profile headlessly (tests the remote unless --no-test)
mcp-github.exe --create-profile mysite --repo "C:\www\mysite" --branch main --headless
mcp-github.exe --edit-profile mysite --author-email "me@example.com"
mcp-github.exe --list-profiles

# Everyday Git (<target> = profile name or repo folder)
mcp-github.exe --init "C:\www\mysite" --remote-url https://github.com/me/mysite.git [--branch main]
mcp-github.exe --status mysite
mcp-github.exe --commit mysite "Fix header layout" [path ...]
mcp-github.exe --push mysite [branch] [--force-with-lease]
mcp-github.exe --pull mysite [branch] [--merge|--ff-only]
mcp-github.exe --sync mysite "Update content"
mcp-github.exe --log mysite 20
```

---

## Building from Source

Requires **.NET Framework 4.8** and MSBuild (Visual Studio 2019/2022/2026):

```powershell
nuget restore src\MCP-Github.csproj -PackagesDirectory src\packages
msbuild src\MCP-Github.csproj /p:Configuration=Release
```

Deploy `src\bin\Release\mcp-github.exe`, `mcp-github.exe.config` and `Newtonsoft.Json.dll` to a folder such as `C:\tools\mcp-github\`.
