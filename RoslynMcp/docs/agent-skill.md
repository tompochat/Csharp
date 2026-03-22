# RoslynMcp — Agent Skill Guide

A Roslyn-powered MCP server exposing 7 tools for C# code analysis and transformation.
This guide helps an agent choose the right tool and sequence calls effectively.

---

## Tool Selection Reference

| Task | Tool |
|------|------|
| List all errors/warnings in a file | `diagnostics` |
| Inspect the AST of a specific node/method | `inspect` |
| Find all call sites of a method | `find` (methodCall) |
| Find all nodes of a given AST kind | `find` (syntaxKind) |
| Find all usages of a symbol across a solution | `find_references` |
| Preview/apply a code style fix (IDE*/CA*) | `apply_fix` |
| Search-and-replace with structural patterns | `transform` |
| Compile and check the build | `verify_build` |

---

## Tool Details

### `diagnostics`
Returns Roslyn compiler and analyzer diagnostics for a `.cs` file.

- Requires the file to be inside a `.csproj` (MSBuildWorkspace is used).
- IDE* diagnostics (e.g. `IDE0008`, `IDE0055`) require a project — they won't appear on isolated files.
- Use `severity` to filter: `"error"`, `"warning"`, `"info"`, `"hidden"`.
- Cold start loads MSBuildWorkspace (10–30 s); subsequent calls reuse the cache.

```
diagnostics(file="src/Services/UserService.cs")
diagnostics(file="src/Services/UserService.cs", severity="error")
```

### `inspect`
Shows the syntax tree and/or symbol info for a named type/member.

- Use to understand structure before writing a `transform` pattern.
- `showTypes=true` annotates each node with its inferred type (slower).
- `depth` limits tree depth to reduce noise (default 5).

```
inspect(file="src/Services/UserService.cs", symbol="GetById")
inspect(file="src/Services/UserService.cs", symbol="UserService", depth=3)
```

### `find`
Searches for method call sites or AST node kinds inside one or more files.

- `methodCall`: finds invocation expressions by simple method name.
- `syntaxKind`: finds all AST nodes of that kind (`LocalDeclarationStatement`, `IfStatement`, etc.).
- `file` accepts a path, a glob (`src/**/*.cs`), or a semicolon-separated list.
- Results are paginated — check `hasMore` and use `offset` to page through.
- **For structural/pattern matching, use `transform` with `dryRun=true` instead.**

```
find(file="src/**/*.cs", methodCall="GetById")
find(file="src/Services/UserService.cs", syntaxKind="IfStatement")
```

### `find_references`
Cross-file symbol search using Roslyn's full semantic model.

- Resolves fuzzy/partial names: `"GetById"` → `"MyApp.Services.UserService.GetById(int)"`.
- If ambiguous, returns candidates — re-call with the fully-qualified name.
- `kind`: `"references"` (default), `"callers"`, `"implementations"`, `"overrides"`, `"derived"`.
- `scope`: `"solution"` (default), `"project"`, `"file"`.
- Provide `file` to help the tool discover the solution root.
- Cold start is 10–30 s (MSBuildWorkspace load).

```
find_references(symbol="GetById", file="src/Services/UserService.cs")
find_references(symbol="IUserRepository", kind="implementations")
find_references(symbol="BaseService", kind="derived")
```

### `apply_fix`
Applies a single IDE* or CA* diagnostic fix using `dotnet format`.

- IDE* codes (`IDE0001`–`IDE9999`) → `dotnet format style`
- CA* and other analyzer codes → `dotnet format analyzers`
- Always call `diagnostics` first to identify the specific ID.
- Use `dryRun=true` to preview the diff before committing.
- The response includes a git warning if there are uncommitted changes.
- One diagnostic ID per call; call repeatedly for multiple issues.

```
apply_fix(file="src/Services/UserService.cs", diagnosticId="IDE0008", dryRun=true)
apply_fix(file="src/Services/UserService.cs", diagnosticId="IDE0008")
apply_fix(file="src/Services/UserService.cs", diagnosticId="CA1822")
```

### `transform`
AST-aware structural search-and-replace using `{placeholder}` wildcards.

- `{placeholder}` binds to any single expression node.
- The same placeholder name used in both `from` and `to` substitutes the captured expression.
- Matching is structural (not textual) — whitespace, comments, and formatting are ignored.
- Non-nested: if a pattern matches a node, its children are not re-matched.
- `file` accepts a path, a glob, or a semicolon-separated list.
- Use `dryRun=true` to preview all matches without modifying files.
- Call `verify_build` after a non-dry-run transform.

```
transform(file="src/**/*.cs", from="{obj}.GetById({id})", to="{obj}.FindByIdAsync({id})", dryRun=true)
transform(file="src/**/*.cs", from="{obj}.GetById({id})", to="{obj}.FindByIdAsync({id})")
transform(file="src/Services/UserService.cs", from="return {x} ?? {y}", to="return {x} ?? throw new InvalidOperationException()")
```

**Limitations:**
- `{placeholder}` matches a single expression only — cannot match identifier names (method/type names), variable-length argument lists, or statements.
- Cannot rename a symbol (use IDE rename refactoring instead).
- Cannot match across statement boundaries.

### `verify_build`
Runs `dotnet build` and returns structured errors/warnings.

- Accepts a `.cs` file (auto-discovers `.csproj`/`.sln`) or a direct project path.
- Returns errors and warnings as structured objects with `file`, `line`, `column`, `code`, `message`.
- Always call after `transform` or `apply_fix` (non-dry-run) to confirm correctness.
- First call is slow (MSBuild toolchain load); incremental builds are much faster.

```
verify_build(file="src/Services/UserService.cs")
verify_build(file="MyApp.sln", configuration="Release")
```

---

## Common Workflows

### 1. Find and fix a code style issue
```
1. diagnostics(file="...", severity="warning")        # identify IDE*/CA* codes
2. apply_fix(file="...", diagnosticId="IDE0008", dryRun=true)   # preview diff
3. apply_fix(file="...", diagnosticId="IDE0008")                # apply
4. verify_build(file="...")                           # confirm nothing broke
```

### 2. Bulk rename a method call pattern
```
1. find(file="src/**/*.cs", methodCall="GetById")     # understand scope
2. transform(file="src/**/*.cs", from="{obj}.GetById({id})", to="{obj}.FindByIdAsync({id})", dryRun=true)
3. transform(file="src/**/*.cs", from="{obj}.GetById({id})", to="{obj}.FindByIdAsync({id})")
4. verify_build(file="MyApp.sln")
```

### 3. Understand call graph before refactoring
```
1. find_references(symbol="GetById", kind="callers", file="src/Services/UserService.cs")
2. inspect(file="src/Services/UserService.cs", symbol="GetById")
3. transform(...) or apply_fix(...) as needed
4. verify_build(file="...")
```

### 4. Find all subclasses of a base type
```
1. find_references(symbol="BaseRepository", kind="derived", file="src/Data/BaseRepository.cs")
```

### 5. Fix all occurrences of a pattern across the codebase
```
1. transform(file="src/**/*.cs", from="...", to="...", dryRun=true, maxResults=100)  # review all
2. transform(file="src/**/*.cs", from="...", to="...", dryRun=false)                 # apply all
3. verify_build(file="MySolution.sln")
```

---

## Tips and Gotchas

- **Always `dryRun=true` first** for `transform` and `apply_fix` before writing changes.
- **`diagnostics` before `apply_fix`**: You need the exact diagnostic code (e.g. `IDE0008`, not `"use explicit type"`).
- **Cold starts**: `diagnostics`, `find_references`, and `verify_build` load MSBuild on first call. Budget 10–30 s.
- **Ambiguous symbols**: If `find_references` returns `candidates`, pick the right one and re-call with the full FQN.
- **Git safety**: Both `apply_fix` and `transform` warn when the target file has uncommitted changes. Commit or stash first.
- **Pagination**: All search tools return `totalMatches`, `returned`, and `hasMore`. Use `offset` to page through large result sets.
- **`transform` cannot rename identifiers**: Use `find_references` + IDE rename for identifier renaming. `{placeholder}` only matches expression nodes.
- **One fix at a time**: `apply_fix` applies one diagnostic ID per call. For many issues, call in sequence.
- **`verify_build` is the safety net**: Always run after any non-dry-run modification.
