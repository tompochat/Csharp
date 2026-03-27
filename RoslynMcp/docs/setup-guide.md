# Roslyn MCP Setup Guide

## Prerequisites

- .NET 8+ SDK installed (`dotnet --version`)
- `dotnet format` available (ships with the SDK since .NET 6)
- The RoslynMcp server binary published (see below)

## Understanding the Two Layers

There are two separate things to configure, and both are required:

### Layer 1: MCP Connection (capability)

This tells the agent platform "there is a Roslyn MCP server you can connect to." Once connected, the agent sees the 6 tools in its tool list. This is a one-time setup per machine or per project.

### Layer 2: Agent Rules (behavioral triggers)

This tells the agent "WHEN to use the tools." Without rules, the agent sees the tools but defaults to grep+edit for most operations. Rules inject trigger conditions like "when build fails with CS1061, use `get_completions` instead of guessing."

**Both layers are needed.** Layer 1 without Layer 2 means the tools exist but rarely get used at the right moment. Layer 2 without Layer 1 means the agent is told to use tools it can't access.

---

## Automated Setup

The fastest path. Run from the RoslynMcp project root:

```powershell
.\setup-roslyn-mcp.ps1 -TargetProject "C:\Source\MyApp"
```

Force a fresh publish if you want to rebuild the server even when the existing output looks current:

```powershell
.\setup-roslyn-mcp.ps1 -TargetProject "C:\Source\MyApp" -ForcePublish
```

The script now does the following before writing project files:

- Verifies `dotnet` is available in PATH
- Verifies the installed SDK is .NET 8 or newer
- Publishes `RoslynMcp.Server` when the output is missing, stale, or `-ForcePublish` is used
- Copies Cursor/OpenCode rule files and appends the Roslyn section to `CLAUDE.md` when needed
- Creates or updates `.mcp.json` by merging the `roslyn` server entry without overwriting unrelated MCP servers

It is safe to run repeatedly. Existing rule files are skipped, `CLAUDE.md` is not appended twice, and `.mcp.json` is skipped when the `roslyn` entry already matches the desired configuration.

---

## Manual Setup

### Step 1: Publish the Server Binary

From the RoslynMcp project root:

```bash
dotnet publish src/RoslynMcp.Server/RoslynMcp.Server.csproj -c Release
```

The binary will be at:
```
src/RoslynMcp.Server/bin/Release/net8.0/RoslynMcp.Server.exe
```

Note this full path -- you'll need it for the MCP config.

### Step 2: Configure Your Agent Platform

Pick the platform(s) you use:

---

#### Cursor

**MCP Connection:** Create `.mcp.json` in your target project root:

```json
{
  "mcpServers": {
    "roslyn": {
      "type": "stdio",
      "command": "C:\\path\\to\\RoslynMcp.Server.exe"
    }
  }
}
```

Replace the path with your actual published binary path.

If `.mcp.json` already exists and contains other MCP servers, add the `roslyn` entry under `mcpServers` instead of replacing the whole file.

**Agent Rules:** Create `.cursor/rules/roslyn-mcp.mdc` in your target project:

```yaml
---
description: Roslyn MCP trigger rules for C# semantic operations
globs: ["**/*.cs", "**/*.csproj", "**/*.sln"]
alwaysApply: false
---

When working on C# files, these Roslyn MCP tools are available:

- `dotnet build` fails with CS1061/CS0117/CS7036/CS1501
  -> Do NOT guess. Use `get_completions` to find actual type members.
- Writing calls on NuGet/framework types you're unsure about
  -> Use `get_completions` BEFORE writing the call.
- Rename a symbol across the solution
  -> Use `rename` with dryRun=true first. NOT grep+replace.
- Changing a public method signature or interface
  -> Use `find_references` (kind=callers/implementations) to check impact first.
- Same structural change across 10+ instances
  -> Use `transform` with dryRun=true first. Do NOT manually edit each.
- Apply code style fixes (IDE*/CA*)
  -> Use `diagnostics` to find the ID, then `apply_fix`.
```

**Verify:** Open any `.cs` file in the project. The MCP tools should appear in Cursor's tool list. You can check by asking the agent "What MCP tools are available?"

---

#### Claude Code

**MCP Connection:** Create `.mcp.json` in your target project root (same format as Cursor above), or add globally to `~/.claude.json`:

```json
{
  "mcpServers": {
    "roslyn": {
      "type": "stdio",
      "command": "C:\\path\\to\\RoslynMcp.Server.exe"
    }
  }
}
```

If the file already contains other MCP servers, merge the `roslyn` entry into the existing `mcpServers` object.

**Agent Rules:** Create `CLAUDE.md` in your target project root:

```markdown
# Roslyn MCP Tools

When working on C# files in this repository, use the Roslyn MCP tools for semantic operations:

- `dotnet build` fails with CS1061/CS0117/CS7036/CS1501
  -> Do NOT guess. Use `get_completions` to find actual type members.
- Writing calls on NuGet/framework types you're unsure about
  -> Use `get_completions` BEFORE writing the call.
- Rename a symbol across the solution
  -> Use `rename` with dryRun=true first. NOT grep+replace.
- Changing a public method signature or interface
  -> Use `find_references` (kind=callers/implementations) to check impact first.
- Same structural change across 10+ instances
  -> Use `transform` with dryRun=true first. Do NOT manually edit each.
- Apply code style fixes (IDE*/CA*)
  -> Use `diagnostics` to find the ID, then `apply_fix`.

## Build-Fail-Fix Loop

When `dotnet build` reports CS1061 ("does not contain a definition for"):
1. Call `get_completions(file="<failing-file>", typeName="<the-type>")` to see what members actually exist.
2. Fix the call to use the correct member name/signature.
3. Re-run `dotnet build` to verify.

Do NOT guess API names. The MCP server has the full Roslyn semantic model with all NuGet and framework references loaded.
```

If `CLAUDE.md` already exists, append the above content to it.

**Verify:** Ask Claude Code "What tools do you have available?" -- it should list the 6 Roslyn MCP tools.

---

#### OpenCode

**MCP Connection:** Add the server to your OpenCode configuration:

```json
{
  "mcp": {
    "roslyn-mcp": {
      "type": "local",
      "command": ["C:\\path\\to\\RoslynMcp.Server.exe"],
      "enabled": true
    }
  }
}
```

If you already have other OpenCode MCP servers configured, keep them and add `roslyn-mcp` alongside them.

**Agent Rules:** Create `docs/opencode-instructions.md` in your target project with the same trigger rules content as the Claude Code section above.

**Verify:** Check the OpenCode tool list to confirm the 6 tools appear.

---

## What the 6 Tools Do

| Tool | Purpose | When to use |
|------|---------|-------------|
| `get_completions` | Look up type members (methods, properties) | Build fails with CS1061, or unsure about an API |
| `rename` | Solution-wide semantic rename | Renaming any symbol used across files |
| `find_references` | Find callers, implementations, overrides | Before changing a public API or interface |
| `transform` | AST-aware bulk search-and-replace | Same structural change in 10+ locations |
| `diagnostics` | List compiler errors and style issues | Discovering what diagnostic IDs exist |
| `apply_fix` | Apply IDE*/CA* fixes via dotnet format | Batch-fixing a specific diagnostic |

## First Call Performance

The first tool call that loads an MSBuildWorkspace takes 10-30 seconds (solution parsing). Subsequent calls use the cached workspace and return in milliseconds. The response includes `workspaceLoadMs` on cold starts so you can tell the difference.

## Troubleshooting

**Agent doesn't use the MCP tools:** Check that both `.mcp.json` (connection) and the rule file (triggers) exist in the project. The connection alone is not enough.

**"Could not find a .csproj or .sln file":** The `file` parameter must point to a `.cs` file inside a project. The server scans upward to find the nearest `.csproj` or `.sln`.

**False-positive CS* errors:** If `diagnostics` reports errors that `dotnet build` doesn't, the MSBuildWorkspace may have loaded incompletely. Try `dotnet restore` first, or pass a `.sln` file path instead of a `.csproj`.

**Server fails to start:** Ensure the .NET 8+ SDK is installed and `dotnet` is in PATH. The server needs MSBuild to load workspaces.

**Automated setup says your SDK is too old:** Install .NET 8 or newer, then rerun `.\setup-roslyn-mcp.ps1`.

**Automated setup says `.mcp.json` is invalid:** Fix or remove the invalid JSON file, then rerun the script so it can merge the `roslyn` entry safely.

**Automated setup skipped publish but you want a rebuild:** Rerun the script with `-ForcePublish`.
