# Roslyn MCP Server for AI Agent Code Transformations

## Problem Statement

When AI coding agents (like those in opencode/Claude Code) need to perform repetitive code transformations across large files — for example, replacing the same pattern 100 times — they fail. The LLM tries to read and rewrite the file manually, loses track, skips instances, or corrupts code. This happens because LLMs are bad at mechanical, repetitive work but good at understanding *what* transformation is needed.

## Goal

Build a .NET MCP (Model Context Protocol) server (`roslyn-mcp`) that AI agents can connect to natively. The server leverages the Roslyn compiler platform to perform **deterministic, exhaustive code analysis and transformation** on C# files. The agent's job becomes: decide *what* to do, then delegate the *doing* to the tool.

### Why MCP Instead of a Bare CLI

After analyzing [SharpToolsMCP](https://github.com/kooshi/SharpToolsMCP) — an existing project that takes the MCP approach — and how opencode handles tool integration, MCP is the better delivery mechanism:

- **Automatic tool discovery.** With a CLI + skill file, the agent has to read the skill and remember the commands. With MCP, opencode automatically discovers available tools from the server's tool definitions — they're injected into the agent's context like built-in tools.
- **Structured input/output.** MCP tools have typed parameter schemas and return structured responses. No need to construct shell command strings or parse stdout.
- **Native opencode support.** opencode has first-class MCP support — just add the server to config and the tools appear. No custom wiring needed.
- **The tool also works as a CLI.** The same binary can run as both an MCP stdio server and a standalone CLI tool, so you get both integration modes.

### Inspirations from SharpToolsMCP

We reviewed [SharpToolsMCP](https://github.com/kooshi/SharpToolsMCP) which solves a broader problem (full IDE replacement for AI). Our project is more focused — specifically targeting repetitive pattern transformations — but we adopt several ideas from their design:

1. **MCP as the delivery mechanism** — auto-discoverable tools instead of relying on skill files alone
2. **FindReferences + FindCallers/FindImplementations/FindOverrides** — rich cross-solution symbol navigation
3. **Three-level workspace caching** — compilation cache, semantic model cache, and reflection type cache, each with independent invalidation
4. **`DesignTimeBuild: true` for MSBuildWorkspace** — critical config for correct type resolution
5. **File glob patterns for multi-file operations** — `find` and `transform` can target many files at once
6. **DiffPlex for diff output** — proper before/after diffs in transform previews instead of raw code snippets
7. **Lightweight validation after every transformation** — instant feedback without full compilation
8. **Token-efficient output** — strip indentation and minimize response size to preserve agent context
9. **ICSharpCode.Decompiler for `inspect`** — can inspect compiled-only assemblies, not just source files

What we explicitly **don't** take from SharpToolsMCP:
- Their `FindAndReplace` is regex-based — we use **syntax-tree-aware** pattern matching (more robust)
- Their explicit `LoadSolution` requirement — we use **auto-discovery** (scan upward from the file path)
- Their full IDE scope (member add/overwrite/move/rename) — overkill for our focused use case
- Their Git auto-commit on every change — overkill, but we adopt a lighter **git safety check** before mutations

## Architecture

```
┌─────────────────────────────────────────────────┐
│  AI Agent (opencode / Claude Code)              │
│  - Understands user intent                      │
│  - Decides which transformation to apply        │
│  - Calls roslyn-mcp tools (auto-discovered)     │
│  - Verifies results                             │
└──────────────┬──────────────────────────────────┘
               │ MCP stdio protocol
               ▼
┌─────────────────────────────────────────────────┐
│  roslyn-mcp Server                              │
│                                                 │
│  Tools:                                         │
│  ├── diagnostics      (list issues in a file)   │
│  ├── find             (find pattern matches)    │
│  ├── find_references  (find symbol usages)      │
│  ├── apply_fix        (apply a Roslyn code fix) │
│  ├── transform        (pattern replacement)     │
│  ├── inspect          (show syntax tree/types)  │
│  └── verify_build     (full compilation check)  │
│                                                 │
│  Design Principles:                             │
│  - Lightweight validation after every mutation  │
│  - FQN fuzzy matching for symbol resolution     │
│  - Token-efficient output (stripped indentation)│
│  - Syntax-tree-aware patterns (not regex)       │
│  - File glob support for multi-file operations  │
│  - Git safety check before every mutation       │
│                                                 │
│  Powered by: Roslyn APIs + dotnet format        │
│  - Microsoft.CodeAnalysis.CSharp                │
│  - Microsoft.CodeAnalysis.CSharp.Workspaces     │
│  - Microsoft.CodeAnalysis.Workspaces.MSBuild    │
│  - ModelContextProtocol SDK                     │
│  - dotnet format (runtime dependency for IDE*)  │
└─────────────────────────────────────────────────┘
```

### Workspace Lifecycle Management

Managing the MSBuildWorkspace is a critical architectural concern. Loading it is expensive (10–30 seconds for large solutions) and must be cached across tool calls.

**Auto-discovery:** Every tool that accepts a `file` parameter scans upward from that path to find the nearest `.csproj` or `.sln`. No explicit load step is needed from the agent.

**Three-level cache (adopted from SharpToolsMCP):**
- **Compilation cache** (keyed by `ProjectId`) — avoids repeated compilation for the same project.
- **Semantic model cache** (keyed by `DocumentId`) — avoids re-computing semantic models for unchanged files.
- **Reflection type cache** (keyed by fully-qualified type name) — populated by scanning assemblies via `MetadataLoadContext`; expensive to build, so it survives cache refreshes.

**Invalidation strategy:**
- After any mutation tool writes a file, it calls `RefreshCurrentSolution()` which clears the compilation and semantic model caches but preserves the reflection type cache (which doesn't change when source files change).
- `workspace.TryApplyChanges()` is used to propagate in-memory edits through Roslyn's document model.
- Full `UnloadSolution()` clears all three caches (e.g., if the `.csproj` itself changes).

**First call latency:** The first tool call that triggers workspace load on a large solution will be slow. The tool response includes a `"workspaceLoadMs"` field so the agent knows this was a cold start, not a hang.

**`DesignTimeBuild: true`:** MSBuildWorkspace must be created with `DesignTimeBuild: true` to correctly resolve types and references without executing build targets. Without this, type resolution is unreliable.

## MCP Tools — Detailed Specification

### Design Principles Applied to All Tools

- **Built for large files.** Unlike tools that send entire file contents back to the agent (which chokes on files over ~1000 lines), our tools are designed so the agent **never needs to see the full file**. The Roslyn engine processes the file internally — regardless of size — and returns only compact summaries, match locations, and transformation results. A 5000-line file is no different from a 50-line file from the agent's perspective.
- **File glob support.** The `file` parameter on `find` and `transform` accepts glob patterns (e.g., `src/**/*.cs`) powered by `Microsoft.Extensions.FileSystemGlobbing`. Single-file and multi-file operations use the same interface.
- **Pagination on search results.** Tools that return variable-length results (`find`, `find_references`, `diagnostics`) support `maxResults` and `offset` parameters. This prevents accidental context window floods from overly broad queries.
- **Token-efficient output:** All code snippets returned by the tools have leading indentation stripped to save tokens. This doesn't affect the agent's ability to understand the code, and the actual files on disk retain their formatting.
- **Diff output for mutations:** Transformation results use [DiffPlex](https://github.com/mmanela/diffplex) to return unified diffs instead of raw before/after snippets. This is more compact and easier to read.
- **FQN fuzzy matching:** Any tool that accepts a symbol name supports partial/imprecise names. The agent can say `"GetById"` instead of `"MyApp.Services.UserService.GetById(int)"` and the tool resolves it. If ambiguous, candidates are returned for clarification.
- **Git safety check before mutations:** Every tool that modifies code (`apply_fix`, `transform`) checks whether the target file is tracked by git. If it is and has uncommitted changes, the response includes a `"gitWarning"` field. If git is not present, the tool proceeds normally. This prevents the agent from silently discarding work-in-progress.
- **Lightweight validation on mutations:** Every tool that modifies code automatically runs Roslyn's in-memory `semanticModel.GetDiagnostics()` and includes the result in the response. This catches most errors in milliseconds without a full build.

---

### 1. `roslyn-mcp diagnostics`

**Purpose:** Run Roslyn analyzers on a file and list all diagnostics (warnings, suggestions, style issues).

**Implementation note:** CS* (compiler) and CA* (code analysis) diagnostics are detected via Roslyn's `CompilationWithAnalyzers` API directly. IDE* style diagnostics (IDE0008, IDE0063, etc.) are detected by shelling out to `dotnet format --verify-no-changes --diagnostics <ID>`, which is the supported mechanism for running style rules outside Visual Studio.

**Parameters:**
```json
{
  "file": "MyFile.cs",
  "severity": null,         // optional: "error" | "warning" | "suggestion"
  "diagnosticId": null,     // optional: "IDE0008", "IDE0063", CS0103, "CA1822", etc.
  "maxResults": 20,
  "offset": 0
}
```

**Output (JSON):**
```json
{
  "total": 134,
  "returned": 20,
  "offset": 0,
  "hasMore": true,
  "diagnostics": [
    {
      "id": "IDE0008",
      "message": "Use explicit type instead of 'var'",
      "severity": "suggestion",
      "location": { "line": 14, "column": 5 },
      "fixAvailable": true
    }
  ]
}
```

**Why the agent needs this:** Before fixing anything, the agent needs to know what issues exist and how many there are.

---

### 2. `roslyn-mcp find`

**Purpose:** Find all occurrences of a syntax pattern in one or more files. The `file` parameter accepts glob patterns.

**Parameters:**
```json
{
  "file": "src/**/*.cs",    // supports glob patterns
  "methodCall": null,       // simple: find by method name, e.g. "GetById"
  "syntaxKind": null,       // advanced: "LocalDeclarationStatement", etc.
  "pattern": null,          // template: "var {name} = {expr}.GetById({args})"
  "maxResults": 20,
  "offset": 0
}
```

**Output (JSON):**
```json
{
  "totalMatches": 97,
  "returned": 20,
  "offset": 0,
  "hasMore": true,
  "matches": [
    {
      "file": "Services/UserService.cs",
      "line": 14,
      "code": "var result = _repository.GetById(id);",
      "captures": {
        "name": "result",
        "expr": "_repository",
        "args": "id"
      }
    }
  ]
}
```

**Why the agent needs this:** Deterministic, exhaustive search across any number of files. Every instance found, no exceptions. The agent can review the matches and decide whether to proceed.

---

### 3. `roslyn-mcp apply_fix`

**Purpose:** Apply a built-in Roslyn code fix to one or all instances of a diagnostic.

**Implementation note:** IDE* style fixes (IDE0008, IDE0063, etc.) are applied by shelling out to `dotnet format --diagnostics <ID> -- <file>`. CA* and CS* fixes that have registered `CodeFixProvider` implementations are applied via Roslyn's code fix infrastructure. The external interface is identical regardless of which path is taken internally.

**Parameters:**
```json
{
  "file": "MyFile.cs",
  "diagnosticId": "IDE0008",
  "scope": "all",          // "all" | "line"
  "line": null,             // required if scope is "line"
  "dryRun": false
}
```

**Output:**
```json
{
  "applied": 97,
  "file": "MyFile.cs",
  "dryRun": false,
  "gitWarning": null,
  "validation": {
    "errors": 0,
    "warnings": 2,
    "details": []
  }
}
```

**Why the agent needs this:** For standard diagnostics (IDE*, CS*, CA*), the fixes already exist. The agent just needs to trigger them. No LLM rewriting needed at all.

---

### 4. `roslyn-mcp transform`

**Purpose:** Apply a custom pattern-based transformation. This is the most powerful tool — it lets the agent define a find-and-replace using Roslyn's syntax tree, not string matching. The `file` parameter accepts glob patterns for multi-file operations.

**Parameters:**
```json
{
  "file": "src/**/*.cs",   // supports glob patterns
  "find": "var {name} = {expr}.GetById({arg}); if ({name} == null) throw new NotFoundException();",
  "replace": "var {name} = await {expr}.GetByIdAsync({arg}) ?? throw new NotFoundException();",
  "dryRun": false
}
```

**Output:**
```json
{
  "matchesFound": 97,
  "transformationsApplied": 97,
  "filesModified": ["Services/UserService.cs", "Services/OrderService.cs"],
  "dryRun": false,
  "diff": "--- Services/UserService.cs\n+++ Services/UserService.cs\n@@ -14,2 +14,1 @@\n-var result = _repository.GetById(id);\n-if (result == null) throw new NotFoundException();\n+var result = await _repository.GetByIdAsync(id) ?? throw new NotFoundException();\n",
  "gitWarning": null,
  "validation": {
    "errors": 0,
    "warnings": 0,
    "details": []
  }
}
```

**Why the agent needs this:** The agent describes the transformation once, and the tool applies it to every instance across any number of files. The pattern matching is syntax-aware (not regex), so it won't break on formatting differences, comments, or whitespace variations.

#### Pattern Engine Design

The `{placeholder}` syntax is implemented as a custom AST matcher built on top of Roslyn's syntax tree APIs. There is no built-in Roslyn feature for this; it is implemented as follows:

1. **Parse the pattern** as a C# syntax tree. `{placeholder}` tokens are parsed as identifier names (since `{name}` is not valid C#, the parser is given a pre-processed version with placeholder identifiers substituted).
2. **Walk both trees simultaneously** — the pattern tree and the target AST — treating placeholder nodes as wildcards. A placeholder matches any syntactically valid node of the expected kind.
3. **Bind captures** — when a placeholder matches a subtree, the captured subtree is stored under the placeholder's name.
4. **Substitute into the replacement** — the replacement template is parsed the same way, then captures are substituted into the corresponding placeholder positions using `SyntaxNode.ReplaceNode()`.

**Placeholder semantics:**

| Placeholder | Matches |
|---|---|
| `{expr}` | Any single expression (`ExpressionSyntax`) |
| `{name}` | Any identifier (`IdentifierNameSyntax`) |
| `{type}` | Any type name (`TypeSyntax`) |
| `{args}` | An entire argument list (matched as `ArgumentListSyntax`, including surrounding parentheses) |
| `{stmt}` | Any single statement (`StatementSyntax`) |

**Multi-statement patterns:** Matching two or more consecutive statements (e.g., `{stmt1}; {stmt2};`) requires sequence matching within a `BlockSyntax`. This is architecturally distinct from single-node matching and is handled as a separate code path in Phase 4. Multi-statement patterns are a later sub-feature of Phase 4; single-expression and single-statement patterns are the Phase 4 baseline.

**Non-goals for the pattern engine:** The engine does not handle optional syntax elements, alternation, or quantifiers. It is a structural template matcher, not a full pattern language. Complex cases that don't fit the template system should use `syntaxKind` targeting or `methodCall` filtering in the `find` tool, combined with manual post-processing.

---

### 5. `roslyn-mcp find_references`

**Purpose:** Find all usages of a symbol across the loaded solution. Supports FQN fuzzy matching and multiple reference kinds.

**Parameters:**
```json
{
  "symbol": "UserService.GetById",
  "kind": "references",     // "references" | "callers" | "implementations" | "overrides" | "derived"
  "scope": "solution",      // "solution" | "project" | "file"
  "maxResults": 20,
  "offset": 0
}
```

The `kind` parameter maps to different Roslyn APIs:
- `"references"` → `SymbolFinder.FindReferencesAsync()`
- `"callers"` → `SymbolFinder.FindCallersAsync()`
- `"implementations"` → `SymbolFinder.FindImplementationsAsync()`
- `"overrides"` → `SymbolFinder.FindOverridesAsync()`
- `"derived"` → `SymbolFinder.FindDerivedClassesAsync()` / `FindDerivedInterfacesAsync()`

**Output:**
```json
{
  "resolvedFqn": "MyApp.Services.UserService.GetById(int)",
  "kind": "references",
  "totalReferences": 23,
  "returned": 20,
  "offset": 0,
  "hasMore": true,
  "references": [
    {
      "file": "OrderController.cs",
      "line": 45,
      "context": "var user = _userService.GetById(order.UserId);"
    }
  ]
}
```

**FQN fuzzy matching:** The agent can provide imprecise or partial names like `"GetById"`, `"UserService.GetById"`, or `"Services.UserService.GetById"` and the tool resolves them. If ambiguous, candidates are returned for clarification.

**Why the agent needs this:** Before transforming a pattern, the agent should understand the blast radius and related symbols (callers, implementations, overrides). This prevents transformations that break callers in other files.

---

### 6. `roslyn-mcp inspect`

**Purpose:** Show the syntax tree or type information for a section of code. Helps the agent understand what it's working with before constructing a `transform` pattern.

**Parameters:**
```json
{
  "file": "MyFile.cs",
  "line": 14,
  "showTypes": true,
  "fullTree": false
}
```

If the `file` refers to a compiled-only assembly (no source available), the tool falls back to decompilation via ICSharpCode.Decompiler to show reconstructed source and type info.

**Why the agent needs this:** When the agent needs to construct a pattern for `find` or `transform`, it needs to know what the syntax looks like at the AST level.

---

### 7. `roslyn-mcp verify_build`

**Purpose:** Run a full `dotnet build` on the project or solution. Use this **once** after all transformations are complete, not after each individual change.

**Parameters:**
```json
{
  "project": "MyProject.csproj",
  "configuration": "Debug"
}
```

**Output:**
```json
{
  "success": false,
  "errors": [
    {
      "file": "OrderController.cs",
      "line": 45,
      "code": "CS1061",
      "message": "'UserService' does not contain a definition for 'GetByIdAsync'"
    }
  ],
  "warnings": [],
  "elapsed": "12.3s"
}
```

**Cost expectations:**
- Lightweight validation (automatic, after every mutation tool call): **milliseconds** — uses `semanticModel.GetDiagnostics()`
- Full `verify_build`: **10–60 seconds** depending on solution size — use sparingly, once at the end

**Why the agent needs this:** The lightweight validation catches most issues instantly. But some problems only surface during a full compilation — cross-project references, build-time source generators, conditional compilation, etc.

---

## Implementation Plan (Phases)

### Phase 1: Project Setup, MCP Server & Basic Diagnostics ✅ COMPLETE
**Implemented:** `RoslynMcp/` solution with `RoslynMcp.Core` and `RoslynMcp.Server` projects, 16/16 tests passing.

**What was built:**
- `WorkspaceDiscovery` — scans upward for `.csproj`/`.sln`, validates `.cs` file paths
- `WorkspaceManager` — SyntaxTree cache (path + mtime key), single-file compilation with basic framework refs
- `DiagnosticsService` — CS*/semantic errors via Roslyn; IDE*/CA* via `dotnet format --report` (parses `format-report.json` for line numbers)
- `SyntaxInspector` — finds node at 1-based line, dumps AST kind/text/children (depth 2 or 5), best-effort type resolution via single-file compilation
- `ProcessRunner` — subprocess helper for `dotnet format`
- `TokenOptimizer` — strips leading indentation, truncates snippets
- `DiagnosticsTool` + `InspectTool` — MCP tools with `[McpServerToolType]`/`[McpServerTool]` attributes
- `Program.cs` — `AddMcpServer().WithStdioServerTransport()` wired with both tools

**Implementation notes (deviations from plan):**
- MSBuildWorkspace and `Microsoft.Build.Locator` deferred to Phase 2 (MSBL001 conflict requires special asset config; not needed for Phase 1)
- Three-level cache (reflection type cache) deferred to Phase 2 alongside MSBuildWorkspace
- Decompiler fallback for `inspect` deferred to Phase 2 (ICSharpCode.Decompiler not needed without compiled-assembly inspection)
- Renamed `Models.TypeInfo` → `Models.ResolvedTypeInfo` to avoid conflict with `Microsoft.CodeAnalysis.TypeInfo`

### Phase 2: Find & Find References ✅ COMPLETE

- Implement `find` tool:
  - Basic find by method call name
  - Find by syntax node kind
  - File glob pattern support via `Microsoft.Extensions.FileSystemGlobbing`
- Implement `find_references` tool:
  - All five `kind` values: references, callers, implementations, overrides, derived
  - FQN fuzzy matching with candidate disambiguation
- Add pagination to both tools

**Implementation notes:**
- `PatternFinder` — `FindByMethodCallAsync` matches `MemberAccessExpressionSyntax`, `IdentifierNameSyntax`, `MemberBindingExpressionSyntax`; `FindBySyntaxKindAsync` parses SyntaxKind enum case-insensitively; `ExpandFiles` handles both direct paths and glob patterns
- `FqnFuzzyMatcher` — `SymbolFinder.FindDeclarationsAsync` per project; filters by FQN substring/suffix; disambiguates by returning `AmbiguousSymbolResult`
- `ReferenceFinder` — dispatches on `kind`; uses `SymbolFinder.FindReferencesAsync`, `FindCallersAsync`, `FindImplementationsAsync`, `FindOverridesAsync`, `FindDerivedClassesAsync`; workspace auto-discovered from hint file
- `FindTool` + `FindReferencesTool` — MCP tools registered in `Program.cs`
- **MSBL001 fix**: Moved `Microsoft.Build.Locator` from Core → Server only; the `buildTransitive` targets no longer propagate to the test project, fixing the NuGet.Frameworks conflict with the test runner
- **SymbolFinder API fix**: Roslyn 5.x has `IImmutableSet<Project>?` before `CancellationToken`; fixed by using `cancellationToken:` named parameter to skip the optional projects param
- 36 tests pass (16 Phase 1 + 20 Phase 2)

### Phase 3: Apply-Fix ✅ COMPLETE

- Implement `apply_fix` for IDE* rules via `dotnet format` shell-out
- Implement `apply_fix` for CA*/CS* rules via Roslyn `CodeFixProvider` infrastructure
- Add `dryRun` support for both paths
- Add git safety check (warn on uncommitted changes)
- Add lightweight validation in response
- Handle file writing safely (workspace `TryApplyChanges`, then refresh cache)

**Implementation notes:**
- Both IDE* and CA* are handled via `dotnet format` shell-out — `dotnet format style` for IDE*, `dotnet format analyzers` for everything else. Roslyn CodeFixProvider MEF composition is avoided (requires the full IDE host; unnecessary given dotnet format covers the same ground)
- `dryRun`: applies dotnet format to the file, reads the new content, restores the original — returns the diff without persisting changes
- Git safety check: `git status --porcelain <file>` — returns null (not a warning error) if git is unavailable or the file is clean
- Diff: DiffPlex `InlineDiffBuilder` produces `+`/`-`/` ` prefixed lines; truncated to 4000 chars via `TokenOptimizer.Truncate`
- Post-fix validation: `GetSingleFileCompilationAsync` + syntax error check; `WorkspaceManager.Invalidate` called to evict the stale cache entry
- `--no-restore` flag passed to dotnet format to avoid slow NuGet restore on every call
- `ApplyFixResult` record: `DryRun`, `FixesApplied`, `ResolvedFile`, `Diff?`, `GitWarning?`, `ValidationError?`, `Error?`
- 45 tests pass (36 Phase 1+2 + 9 Phase 3)

### Phase 4: Transform ✅ COMPLETE

- Build the pattern template parser:
  - Pre-process `{placeholder}` tokens into valid identifier names
  - Parse the result as a C# syntax tree
  - Implement wildcard AST walker with capture binding
  - Implement replacement substitution via `SyntaxNode.ReplaceNode()`
- Implement single-expression and single-statement patterns (baseline)
- Multi-statement sequence matching within `BlockSyntax` — deferred (not needed for core use cases)
- Add file glob support (apply transform across many files)
- Add `dryRun` mode (reports matches without writing files)
- Add git safety check and lightweight syntax validation in response

**Implementation notes:**
- `PatternTemplate` — `{name}` → `__RMcp_name__` encoding via regex; parsed as expression first, then statement fallback; `internal const Prefix/Suffix` for detection
- `PatternMatcher.Match` — recursive structural match over `ChildNodesAndTokens()`; placeholder `IdentifierNameSyntax` binds to ANY node regardless of kind; child count mismatch returns null (argument list arity enforcement); same placeholder bound twice requires structural equivalence
- `PatternSubstitutor.Substitute` — `template.ReplaceNodes(placeholders, ...)` with `WithoutTrivia()` on captured nodes; surrounding trivia applied by the caller
- `TransformService.CollectNonNestedMatches` — top-down recursive walk; when a node matches, return without recursing into children (prevents nested/overlapping matches)
- Apply path uses `TextSpan`-keyed dictionary for the `ReplaceNodes` callback — spans are unique within a parsed tree, so this correctly identifies nodes
- Replacement preserves original node's leading/trailing trivia (indentation, newline) via `.WithLeadingTrivia/.WithTrailingTrivia`
- **Known limitation**: `{placeholder}` can only bind to a single `ExpressionSyntax` node — cannot match variable-length argument lists or identifier tokens (variable/method names in declaration positions)
- 70 tests pass (45 Phase 1–3 + 25 Phase 4)

### Phase 5: Verify Build & Token Efficiency ✅ COMPLETE

- Implement `verify_build` tool (shell out to `dotnet build`, parse structured output)
- Ensure all code snippet outputs have leading indentation stripped
- Add `workspaceLoadMs` field to first-call responses
- Add batch mode for `find`/`transform` (process multiple explicit files in one call)
- Error handling: parse failures, missing projects, zero matches, post-transform validation failures

**Implementation notes:**
- `VerifyBuildService` — `dotnet build <project> --no-incremental --nologo`; regex parses `path(line,col): error|warning CODE: message [proj]` lines; project auto-discovered from .cs file or accepted directly as .csproj/.sln
- `VerifyBuildResult` record: `Success`, `ErrorCount`, `WarningCount`, `ProjectPath`, `Errors[]`, `Warnings[]`, `Error?`; each `BuildDiagnostic` has `File`, `Line`, `Column`, `Severity`, `Code`, `Message`
- **Batch mode** — extended `PatternFinder.ExpandFiles` to support semicolon-separated lists (`file1.cs;file2.cs;src/**/*.cs`); each segment is expanded independently, results are deduplicated and sorted; propagates to both `find` and `transform` tools automatically
- **Indentation audit** — confirmed `TokenOptimizer.StripIndentation` already applied in all code-returning tools: `PatternFinder.ToFindMatch`, `SyntaxInspector.DumpNode`, `ReferenceFinder.ToReferenceItemAsync`, `TransformService.FindMatchesAsync`
- **WorkspaceLoadMs** — already present in `FindReferencesResult`; only MSBuildWorkspace-loading tools need it, and only `find_references` loads one
- 85 tests pass (70 Phase 1–4 + 15 Phase 5)

### Phase 6: Integration Testing & Agent Skill ✅ COMPLETE
- **Agent skill file**: `docs/agent-skill.md` — tool selection guide, common workflows, tips & gotchas
- **Tool description tuning**: Updated all 7 tools; fixed stale "pattern not yet implemented" in `FindTool` to redirect to `transform` with `dryRun=true`
- **End-to-end tests**: `tests/RoslynMcp.Tests/EndToEndTests.cs` — 9 tests covering the full pipeline:
  - Find → Transform (dryRun preview then live apply)
  - Transform → VerifyBuild (valid project + broken transform cases)
  - Multi-file glob expansion
  - Semicolon-separated file lists
  - Pagination across transform results
  - Direct `.csproj` path to verify_build
- **Total tests**: 94 (85 Phase 1–5 + 9 Phase 6)
- **Task #11 closed**: "Wire up FindTool and FindReferencesTool" — confirmed complete since Phase 2

---

## Technical Notes

### Required NuGet Packages
```xml
<!-- Roslyn analysis & workspace -->
<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.*" />
<PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="5.*" />
<PackageReference Include="Microsoft.CodeAnalysis.Workspaces.MSBuild" Version="5.*" />
<PackageReference Include="Microsoft.CodeAnalysis.NetAnalyzers" Version="10.*" />

<!-- MCP Server SDK -->
<PackageReference Include="ModelContextProtocol" Version="1.*" />

<!-- File globbing for multi-file operations -->
<PackageReference Include="Microsoft.Extensions.FileSystemGlobbing" Version="10.*" />

<!-- Diff output for transform previews -->
<PackageReference Include="DiffPlex" Version="1.*" />

<!-- Decompiler fallback for inspect tool -->
<PackageReference Include="ICSharpCode.Decompiler" Version="9.*" />

<!-- Reflection type cache -->
<PackageReference Include="System.Reflection.MetadataLoadContext" Version="10.*" />

<!-- CLI fallback (optional, for standalone use) -->
<PackageReference Include="System.CommandLine" Version="2.*" />
```

### Runtime Dependencies
- **.NET 8.0 SDK** — required for running the server
- **`dotnet format`** — required for IDE* diagnostic detection and fix application. Ships with the .NET SDK since .NET 6. The server verifies availability at startup and includes a clear error message if missing.

### Key Roslyn APIs Used
- `CSharpSyntaxTree.ParseText()` — parse a file into a syntax tree
- `CSharpCompilation.Create()` — create a compilation for semantic analysis
- `MSBuildWorkspace.Create()` with `DesignTimeBuild: true` — load projects/solutions
- `SemanticModel.GetDiagnostics()` — lightweight validation (in-memory, no build)
- `SemanticModel.GetTypeInfo()` — resolve types (needed for var-to-explicit)
- `SemanticModel.GetSymbolInfo()` — resolve symbols
- `SymbolFinder.FindReferencesAsync()` — find all usages of a symbol
- `SymbolFinder.FindCallersAsync()` — find all callers of a method
- `SymbolFinder.FindImplementationsAsync()` — find interface implementations
- `SymbolFinder.FindOverridesAsync()` — find method overrides
- `SyntaxNode.DescendantNodes()` — walk the tree to find matches
- `SyntaxNode.ReplaceNode()` — create a new tree with replacements
- `Formatter.FormatAsync()` — reformat modified documents
- `Workspace.TryApplyChanges()` — propagate in-memory edits through Roslyn's document model
- `CompilationWithAnalyzers.GetAnalyzerDiagnosticsAsync()` — run CA* analyzers
- `MetadataLoadContext` — build reflection type cache from assemblies

### Lightweight Validation vs Full Build

**Lightweight validation (automatic, after every mutation):**
- Uses Roslyn's in-memory `semanticModel.GetDiagnostics()` on the modified syntax tree
- Catches: type mismatches, missing members, broken signatures, undeclared variables (CS*)
- Cost: milliseconds (Roslyn's incremental analysis re-checks only affected parts)
- Included automatically in every `apply_fix` and `transform` response

**Full build via `verify_build` tool:**
- Invokes `dotnet build` as a subprocess
- Catches: cross-project issues, build-time source generators, conditional compilation, NuGet problems
- Cost: 10–60 seconds depending on solution size
- Called once by the agent after all transformations are complete

### FQN Fuzzy Matching Strategy

When the agent provides a symbol name like `"GetById"`, the fuzzy matcher:

1. Searches all symbols in the loaded compilation
2. Matches by suffix (e.g., `"GetById"` matches `"MyApp.Services.UserService.GetById"`)
3. If exactly one match → resolve and proceed
4. If multiple matches → return candidates with their full FQNs for the agent to disambiguate
5. If no match → return error with suggestions (did-you-mean)

### Token-Efficient Output

All code returned in tool responses has leading indentation stripped. This saves tokens without affecting the agent's ability to understand the code. Transformation results use DiffPlex unified diffs rather than raw before/after code blocks, which is more compact for large changes. The actual files on disk retain their original formatting.

### Git Safety Check

Before any mutation, the server checks:
1. Is the file under git version control? (`git -C <dir> ls-files --error-unmatch <file>`)
2. Does the file have uncommitted changes? (`git -C <dir> status --porcelain <file>`)

If (2) is true, the response includes `"gitWarning": "file has uncommitted changes"`. The mutation still proceeds — the check is advisory, not blocking. If git is not available or the file is not tracked, `gitWarning` is null.

### Project Structure
```
RoslynMcp/
├── RoslynMcp.sln
├── src/
│   ├── RoslynMcp.Core/              # Shared Roslyn logic
│   │   ├── Workspace/
│   │   │   ├── WorkspaceManager.cs       # Lifecycle, caching, auto-discovery
│   │   │   └── SolutionRefresher.cs      # Cache invalidation after mutations
│   │   ├── Analysis/
│   │   │   ├── DiagnosticsService.cs     # CS*/CA* via Roslyn, IDE* via dotnet format
│   │   │   ├── PatternFinder.cs          # AST pattern matching with {placeholder}
│   │   │   ├── ReferenceFinder.cs        # SymbolFinder wrappers (all 5 kinds)
│   │   │   └── SyntaxInspector.cs        # Syntax tree + type info + decompiler fallback
│   │   ├── Transformation/
│   │   │   ├── CodeFixApplier.cs         # apply_fix: IDE* via dotnet format, CA*/CS* via Roslyn
│   │   │   ├── PatternTransformer.cs     # transform: AST match + substitute
│   │   │   ├── PatternParser.cs          # {placeholder} template → wildcard AST
│   │   │   └── LightweightValidator.cs   # semanticModel.GetDiagnostics() after mutations
│   │   ├── Resolution/
│   │   │   └── FqnFuzzyMatcher.cs        # Partial name → exact Roslyn symbol
│   │   └── Output/
│   │       ├── TokenOptimizer.cs         # Strip leading indentation from snippets
│   │       └── DiffFormatter.cs          # DiffPlex unified diff output
│   │
│   └── RoslynMcp.Server/            # MCP stdio server
│       ├── Program.cs
│       ├── Tools/
│       │   ├── DiagnosticsTool.cs
│       │   ├── FindTool.cs
│       │   ├── FindReferencesTool.cs
│       │   ├── ApplyFixTool.cs
│       │   ├── TransformTool.cs
│       │   ├── InspectTool.cs
│       │   └── VerifyBuildTool.cs
│       └── appsettings.json
│
└── tests/
    └── RoslynMcp.Tests/
```

### Project Must Be Self-Contained
```bash
dotnet publish -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true
```

---

## How to Wire Into opencode

### MCP Server Configuration

```json
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "roslyn-mcp": {
      "type": "local",
      "command": ["dotnet", "run", "--project", "/path/to/RoslynMcp.Server"],
      "enabled": true
    }
  }
}
```

Or with the published binary:
```json
{
  "mcp": {
    "roslyn-mcp": {
      "type": "local",
      "command": ["/path/to/roslyn-mcp"],
      "enabled": true
    }
  }
}
```

---

## Agent Skill Specification

Place this in your agent's instruction directory (e.g., `AGENTS.md`, `.opencode/agent/roslyn.md`).

### Skill File: `roslyn-transforms.md`

```markdown
# Roslyn Code Transformation Tool

## When to Use This Skill

Use `roslyn-mcp` tools instead of manually editing C# code whenever ANY of the following are true:

- You need to apply the **same change more than 3 times** in a file
- You need to apply a **code style rule** (IDE*, CA*, CS* diagnostics)
- You need to **find all occurrences** of a pattern before deciding what to do
- You need to **refactor a pattern** that repeats across a file (or multiple files)
- You need to **understand the impact** of a change across the solution (find references)
- The user asks to "replace all", "convert all", "change every", "migrate", "modernize", or "update all instances"
- You're about to do a find-and-replace that is structural (not just a string swap)

**IMPORTANT:** Do NOT try to manually rewrite large files. Manual editing of
repetitive patterns across large files WILL result in missed instances and errors.

## Decision Tree

1. Is this a known Roslyn diagnostic? (IDE0008, IDE0063, CA1062, etc.)
   → Use `roslyn-mcp apply_fix` with the diagnostic ID

2. Is this a repeating code pattern I can describe structurally?
   → Use `roslyn-mcp transform` with find/replace patterns

3. Do I need to understand how many instances exist before acting?
   → Use `roslyn-mcp find` or `roslyn-mcp diagnostics`

4. Do I need to understand who calls a method/uses a type before changing it?
   → Use `roslyn-mcp find_references` with kind="callers" or "references"

5. Do I need to understand what implements an interface before changing it?
   → Use `roslyn-mcp find_references` with kind="implementations" or "overrides"

6. Do I need to understand the code structure to build a pattern?
   → Use `roslyn-mcp inspect` to see the syntax tree

7. Am I done with all transformations and need to confirm everything compiles?
   → Use `roslyn-mcp verify_build` (only once at the end, not after each change)

8. Is this a one-off, unique change?
   → Edit manually as usual (roslyn-mcp is overkill for single edits)

## Available Tools

### Check for issues
roslyn-mcp diagnostics — run analyzers, filter by severity or diagnostic ID

### Find pattern occurrences (supports file globs)
roslyn-mcp find — find by method call name, syntax kind, or template pattern

### Find symbol references across solution
roslyn-mcp find_references — find all usages of a symbol
  kind: "references" | "callers" | "implementations" | "overrides" | "derived"
  - Supports fuzzy/partial names (e.g., "GetById" instead of full FQN)
  - Use BEFORE transforming to understand the blast radius

### Apply built-in Roslyn fixes
roslyn-mcp apply_fix — apply a known code fix (IDE*, CA*) to one or all instances
  - Includes instant lightweight validation in the response

### Apply custom transformations (supports file globs)
roslyn-mcp transform — syntax-aware find/replace with {placeholder} patterns
  - {expr}: any expression, {name}: any identifier, {args}: argument list, {stmt}: any statement
  - Includes instant lightweight validation in the response
  - Always dry-run first for custom transforms

### Inspect code structure
roslyn-mcp inspect — view syntax tree and resolved types for a line

### Full build verification
roslyn-mcp verify_build — run full dotnet build (EXPENSIVE — use only once at the end)

## Common Roslyn Diagnostic IDs (Quick Reference)

| ID | Description | Example |
|---|---|---|
| IDE0008 | Use explicit type instead of 'var' | `var x = ...` → `string x = ...` |
| IDE0063 | Use simple using statement | `using (var x = ...) { }` → `using var x = ...;` |
| IDE0066 | Use switch expression | `switch` statement → `switch` expression |
| IDE0090 | Simplify new expression | `new List<int>()` → `new()` |
| IDE0028 | Use collection initializers | multiple `.Add()` → initializer syntax |
| IDE0300 | Use collection expression | `new List<int> { 1, 2 }` → `[1, 2]` |
| IDE0290 | Use primary constructors | constructor + field → primary constructor |
| IDE0057 | Use range operator | `.Substring(1, s.Length - 1)` → `s[1..]` |
| IDE0003 | Remove this/Me qualification | `this.field` → `field` |
| IDE0017 | Use object initializers | multiple property sets → object initializer |
| IDE0019 | Use pattern matching (as/null) | `as` + null check → `is` pattern |
| IDE0020 | Use pattern matching (is/cast) | `is` + cast → `is Type name` |
| IDE0029 | Use coalesce expression | `x == null ? y : x` → `x ?? y` |
| IDE0031 | Use null propagation | `if (x != null) x.Method()` → `x?.Method()` |
| IDE0041 | Use is null check | `x == null` → `x is null` |
| IDE0044 | Add readonly modifier | private field never reassigned → `readonly` |
| IDE0270 | Use coalesce expression for nullable | null check + throw → `??` |
| CA1062 | Validate arguments of public methods | missing null checks on params |
| CA1822 | Mark members as static | method doesn't use instance state |

## Workflow Pattern

Always follow this order:

1. **Diagnose/Find** — understand the scope first
2. **Check impact** — use find_references if the change could break callers
3. **Dry-run** — preview the changes before applying
4. **Apply** — execute the transformation (lightweight validation is automatic)
5. **Verify build** — run verify_build ONCE after all changes are done
```

---

## Practical Examples (End-to-End Agent Workflows)

> **Note:** Examples show tool invocations in CLI-style shorthand for readability. In practice the agent calls these as MCP tool invocations with structured JSON parameters.

### Example 1: Replace synchronous repository calls with async

```bash
# Step 1: Check who calls GetById before changing it
roslyn-tool find_references --symbol "UserService.GetById" --kind callers
# → 8 callers across 3 files — all in the same project, safe to proceed

# Step 2: Find all sync calls in the file
roslyn-tool find UserService.cs --method-call "GetById"
# → 47 matches

# Step 3: Transform
roslyn-tool transform UserService.cs \
  --find "{expr}.GetById({args})" \
  --replace "await {expr}.GetByIdAsync({args})" \
  --dry-run
# → Review unified diff, looks correct

roslyn-tool transform UserService.cs \
  --find "{expr}.GetById({args})" \
  --replace "await {expr}.GetByIdAsync({args})"
# → 47 transformations applied, 0 validation errors

# Step 4: Verify build once
roslyn-tool verify_build MyProject.csproj
```

### Example 2: Apply style fixes across the codebase

```bash
# Check scope
roslyn-tool diagnostics LargeFile.cs --id IDE0063
# → 34 instances

# Apply (delegates to dotnet format internally)
roslyn-tool apply-fix LargeFile.cs --id IDE0063 --all
# → 34 fixes applied, 0 validation errors
```

### Example 3: Multi-file pattern replacement

```bash
# Transform across all service files at once
roslyn-tool transform "src/Services/**/*.cs" \
  --find "if ({expr} == null) throw new ArgumentNullException();" \
  --replace "ArgumentNullException.ThrowIfNull({expr});" \
  --dry-run
# → 89 matches across 12 files, review diff

roslyn-tool transform "src/Services/**/*.cs" \
  --find "if ({expr} == null) throw new ArgumentNullException();" \
  --replace "ArgumentNullException.ThrowIfNull({expr});"
# → 89 transformations applied across 12 files

roslyn-tool verify_build MyProject.csproj
```

### Example 4: Understand blast radius before a breaking change

```bash
# What implements IUserRepository before we change the interface?
roslyn-tool find_references --symbol "IUserRepository" --kind implementations
# → 3 implementations: UserRepository, CachedUserRepository, FakeUserRepository

# Who calls GetById across the whole solution?
roslyn-tool find_references --symbol "IUserRepository.GetById" --kind callers
# → 23 callers in 8 files

# Now safe to proceed with the transformation knowing the full scope
```
