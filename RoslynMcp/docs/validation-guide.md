# Roslyn MCP Validation Guide

This guide helps you verify the Roslyn MCP is correctly set up and actually providing value. It contains 6 real-world test scenarios -- one per MCP tool -- that you can run in any C# project where the MCP is configured.

## Before You Start

- Ensure both layers are configured (see [setup-guide.md](setup-guide.md)):
  - `.mcp.json` exists (MCP connection)
  - Rule files exist (`.cursor/rules/roslyn-mcp.mdc`, `CLAUDE.md`, or OpenCode instructions)
- Have a C# project with at least one `.csproj` and some source files
- The project should build cleanly before each test (`dotnet build` passes)

## What to Look For in Responses

- **`workspaceLoadMs`**: Present on the first call (10-30s cold start), absent on subsequent calls (cache hit)
- **`dryRun: true`**: The agent should preview before applying mutations
- **Structured output**: JSON with typed fields, not raw text

## Red Flags

- The agent never calls MCP tools (rules not injected or MCP not connected)
- The agent calls the tool but ignores the response and guesses anyway
- Build failures after mutation tools (`rename`, `transform`, `apply_fix`)
- The agent edits files one-by-one for operations the MCP handles in bulk

---

## Test 1: `get_completions` -- Build-Fail-Fix Loop

This is the highest-impact scenario. It tests whether the agent looks up real API surfaces instead of guessing.

### Setup

In any C# file that uses `HttpClient`, add a call to a method that doesn't exist:

```csharp
using var client = new HttpClient();
var result = await client.GetJson("/api/users");
```

`HttpClient` has no `GetJson` method. This will produce a CS1061 build error.

### Prompt the Agent

> "Fix the build error in this file."

### Expected Behavior (with MCP)

1. Agent runs `dotnet build`, sees: `CS1061: 'HttpClient' does not contain a definition for 'GetJson'`
2. Agent calls `get_completions(file="...", typeName="HttpClient", filter="methods")`
3. Response lists real methods: `GetAsync`, `GetStringAsync`, `GetStreamAsync`, `PostAsync`, etc.
4. Agent fixes the call to `GetStringAsync` (or appropriate method) in one edit
5. `dotnet build` passes

### Expected Behavior (without MCP)

Agent guesses `GetJsonAsync` or `GetFromJsonAsync` (which is an extension method in `System.Net.Http.Json` that may not be referenced). May take 2-3 retry cycles, each adding a failing attempt to the context window.

### How to Verify

Check the agent's tool call history. You should see a `get_completions` call BEFORE the file edit. The fix should be correct on the first attempt after the lookup.

---

## Test 2: `rename` -- Cross-Project Symbol Rename

Tests whether the agent uses semantic rename instead of grep+replace.

### Setup

Create a method that's referenced across multiple files:

```csharp
// In UserService.cs
public class UserService
{
    public User GetById(int id) => _repo.Find(id);
}

// In UserController.cs
var user = _userService.GetById(request.UserId);

// In UserServiceTests.cs
var result = _service.GetById(42);
Assert.NotNull(result);
```

Ensure the project builds and `GetById` appears in at least 3 files.

### Prompt the Agent

> "Rename `GetById` to `FindByIdAsync` across the entire solution."

### Expected Behavior (with MCP)

1. Agent calls `rename(symbol="GetById", newName="FindByIdAsync", file="UserService.cs", dryRun=true)`
2. Response shows all affected files and a diff preview
3. Agent calls `rename(...)` again with `dryRun=false`
4. All references updated in one operation
5. `dotnet build` passes

### Expected Behavior (without MCP)

Agent greps for "GetById", edits files one by one. May miss references in test projects, interface definitions, or cross-project usages. May incorrectly rename unrelated methods with the same name.

### How to Verify

- `rename` tool call in history
- Run `dotnet build` -- should compile cleanly
- Search for "GetById" in the solution -- should find zero results
- Search for "FindByIdAsync" -- should find all the locations that previously had "GetById"

---

## Test 3: `find_references` -- Impact Analysis Before API Change

Tests whether the agent checks the blast radius before making breaking changes.

### Setup

Create an interface with multiple implementations and callers:

```csharp
// IUserRepository.cs
public interface IUserRepository
{
    User GetById(int id);
}

// UserRepository.cs
public class UserRepository : IUserRepository
{
    public User GetById(int id) => ...;
}

// CachedUserRepository.cs
public class CachedUserRepository : IUserRepository
{
    public User GetById(int id) => ...;
}

// Used in 5+ places across controllers and services
var user = _repo.GetById(id);
```

### Prompt the Agent

> "I want to add a `CancellationToken` parameter to `IUserRepository.GetById`. What would break?"

### Expected Behavior (with MCP)

1. Agent calls `find_references(symbol="GetById", kind="implementations", file="IUserRepository.cs")`
2. Response lists: `UserRepository.GetById`, `CachedUserRepository.GetById`
3. Agent calls `find_references(symbol="GetById", kind="callers", file="IUserRepository.cs")`
4. Response lists all 5+ call sites with file names and line numbers
5. Agent presents a complete impact report BEFORE making any edits

### Expected Behavior (without MCP)

Agent greps for "GetById" -- finds text matches but can't distinguish interface implementations from unrelated methods with the same name, can't tell callers from declarations, and misses implementations in other projects.

### How to Verify

- `find_references` tool calls in history (at least 2 calls: implementations + callers)
- The agent should list specific file/line locations
- The agent should NOT start editing files before presenting the impact analysis

---

## Test 4: `transform` -- Bulk Structural Replacement

Tests whether the agent uses AST-aware bulk replacement instead of editing files one by one.

### Setup

Scatter 15+ instances of the old null-check pattern across multiple files, using different variable names:

```csharp
// In various service files:
if (user == null) throw new ArgumentNullException(nameof(user));
if (order == null) throw new ArgumentNullException(nameof(order));
if (product == null) throw new ArgumentNullException(nameof(product));
if (config == null) throw new ArgumentNullException(nameof(config));
// ... 15+ total across multiple files
```

### Prompt the Agent

> "Replace all null-check-throw patterns with `ArgumentNullException.ThrowIfNull()` across the Services folder."

### Expected Behavior (with MCP)

1. Agent calls `transform(file="src/Services/**/*.cs", from="if ({x} == null) throw new ArgumentNullException(nameof({x}));", to="ArgumentNullException.ThrowIfNull({x});", dryRun=true)`
2. Response shows all 15+ matches with file locations and preview diffs
3. Agent calls `transform(...)` again with `dryRun=false`
4. All instances replaced in one operation
5. `dotnet build` passes

### Expected Behavior (without MCP)

Agent opens files one by one, makes the same repetitive edit 15+ times. Likely misses some instances, may get confused by variable name differences, and may make inconsistent changes in later files as context gets crowded.

### How to Verify

- `transform` tool calls in history (dry run + apply)
- Grep for `if (.*== null) throw new ArgumentNullException` -- should find zero matches
- Grep for `ArgumentNullException.ThrowIfNull` -- should find 15+ matches
- `dotnet build` passes

---

## Test 5: `diagnostics` -- Discover Fixable Issues

Tests whether the agent uses the analyzer to find style issues instead of eyeballing the code.

### Setup

Write a C# file with intentional style issues (ensure your `.editorconfig` has rules for these, or use a project that enforces them):

```csharp
using System;
using System.Collections.Generic;
using System.Linq;          // unused
using System.Threading;     // unused

namespace TestApp;

public class StyleTestService
{
    private int _counter;

    public void Process(List<string> items)
    {
        var x = 0;                           // IDE0008 if explicit types preferred
        var result = new List<string>();      // IDE0008
        foreach (var item in items)          // IDE0008
        {
            if (this._counter > 0)           // IDE0003 (this. qualification)
            {
                var upper = item.ToUpper();  // IDE0008
                result.Add(upper);
            }
        }
    }
}
```

### Prompt the Agent

> "What style issues does this file have?"

### Expected Behavior (with MCP)

1. Agent calls `diagnostics(file="StyleTestService.cs")`
2. Response returns a structured list of IDE* codes with line numbers:
   - IDE0005 (unused usings) at lines 3-4
   - IDE0008 (use explicit type) at multiple lines
   - IDE0003 (remove this. qualification) at the relevant line
3. Agent presents these as a clear list with specific codes and locations

### Expected Behavior (without MCP)

Agent reads the file and tries to manually spot issues. It might catch obvious ones like unused usings but will miss IDE-specific rules that depend on `.editorconfig` settings. `dotnet build` doesn't report style suggestions.

### How to Verify

- `diagnostics` tool call in history
- The response should contain specific IDE codes (IDE0005, IDE0008, IDE0003), not vague descriptions
- Line numbers should be accurate

---

## Test 6: `apply_fix` -- Batch Style Fix

Tests whether the agent applies fixes in bulk via dotnet format instead of manual one-by-one edits.

### Setup

Use the same file from Test 5 (or any file with 5+ instances of a single IDE diagnostic). IDE0008 (var vs explicit type) is a good choice if your `.editorconfig` enforces explicit types.

### Prompt the Agent

> "Fix all IDE0008 issues in this file."

### Expected Behavior (with MCP)

1. Agent calls `diagnostics(file="StyleTestService.cs")` to confirm IDE0008 instances exist
2. Agent calls `apply_fix(file="StyleTestService.cs", diagnosticId="IDE0008", dryRun=true)`
3. Response shows a diff with all `var` replaced by explicit types (e.g., `int x`, `List<string> result`)
4. Agent calls `apply_fix(...)` with `dryRun=false`
5. All instances fixed in one shot
6. Agent optionally calls `diagnostics` again to confirm IDE0008 count is 0

### Expected Behavior (without MCP)

Agent reads the file and manually replaces `var` with explicit types one by one. High chance of mistakes: the agent must infer the correct type for each `var` usage, which requires understanding the right-hand side expression. For complex expressions or chained methods, the agent often gets the type wrong.

### How to Verify

- `apply_fix` tool call in history (dry run + apply)
- The diff should show concrete type replacements (not just removing `var`)
- `dotnet build` passes after the fix
- Running `diagnostics` again shows 0 IDE0008 issues

---

## Success Criteria Summary

For each test:

| Criterion | Pass | Fail |
|-----------|------|------|
| Agent calls the MCP tool | Tool call visible in history | Agent edits files manually |
| Correct on first attempt | Fix works after MCP lookup | Multiple retry cycles |
| Build passes after mutations | `dotnet build` succeeds | Build errors remain |
| No manual fallback | MCP handles the bulk operation | Agent edits one-by-one |

## Estimating Token Savings

The primary savings come from eliminating retry cycles:

- **Without MCP**: Build fails -> guess -> build fails -> guess again -> maybe succeeds = 3-4 round trips, each consuming tokens for the full file + error message + response
- **With MCP**: Build fails -> lookup -> correct fix = 1 round trip after the lookup

For a typical CS1061 fix on a file with NuGet dependencies, this saves roughly 2-3 unnecessary round trips per error. On a session with 5 build errors, that's 10-15 fewer round trips -- significant in both tokens and wall-clock time.

For bulk operations (`transform`, `apply_fix`), the savings scale with the number of instances. Manually editing 15 occurrences consumes ~15x the tokens of a single `transform` call.
