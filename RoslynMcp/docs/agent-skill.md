# RoslynMcp — Agent Skill Guide

A Roslyn-powered MCP server exposing 6 semantic tools for C# code analysis and transformation.
This guide helps an agent choose the right tool and sequence calls effectively.

---

## Decision Tree

```
Need to...
├── Know what members a type has? ──────────> get_completions
├── Build failed with CS1061/CS0117? ───────> get_completions (look up the type)
├── Rename a symbol across the solution? ───> rename (dryRun=true first)
├── Find all callers/implementations? ──────> find_references
├── Apply the same structural change ×N? ──> transform (dryRun=true first)
├── Fix IDE*/CA* style diagnostics? ────────> diagnostics → apply_fix
└── None of the above ─────────────────────> Use standard shell/file tools
```

---

## Tool Reference (6 tools)

### `get_completions`
Returns members (methods, properties, fields, events) of a C# type from the full semantic model, including NuGet and framework types.

**Two modes:**
- **Mode A (by type name):** `get_completions(file="src/Svc.cs", typeName="HttpClient")`
- **Mode B (by position):** `get_completions(file="src/Svc.cs", line=42, column=15)`

Use when:
- You're unsure which methods/properties exist on a type
- `dotnet build` fails with CS1061, CS0117, CS7036, or CS1501
- You need to verify an API surface before writing code

### `rename`
Renames a C# symbol across the entire solution using Roslyn's semantic renamer.

```
rename(symbol="GetById", newName="FindByIdAsync", file="src/Svc.cs", dryRun=true)
```

Use when:
- Renaming a method, class, property, or field
- The symbol is used across multiple files/projects
- grep+replace would miss overloads or cross-project references

### `find_references`
Finds all usages of a symbol across a solution using Roslyn semantic analysis.

```
find_references(symbol="GetById", kind="callers", file="src/Svc.cs")
```

Kinds: `references`, `callers`, `implementations`, `overrides`, `derived`.

Use when:
- Checking impact before changing a public API
- Finding all implementors of an interface
- Finding all subclasses of a base type

### `transform`
AST-aware structural search-and-replace across C# files using `{placeholder}` wildcards.

```
transform(file="src/**/*.cs", from="{obj}.GetById({id})", to="{obj}.FindByIdAsync({id})", dryRun=true)
```

Each `{placeholder}` binds to a single expression. Use when:
- The same structural change must be applied to 10+ locations
- Manual editing would be error-prone and tedious

### `diagnostics`
Returns compiler errors (CS*) and style issues (IDE*/CA*) for a C# file.

```
diagnostics(file="src/Svc.cs")
diagnostics(file="src/Svc.cs", severity="error")
```

Use when:
- You need to discover diagnostic IDs before calling `apply_fix`
- You want a quick overview of issues in a file

### `apply_fix`
Applies a single IDE*/CA* diagnostic fix using `dotnet format`.

```
apply_fix(file="src/Svc.cs", diagnosticId="IDE0008", dryRun=true)
```

Use when:
- Applying code style fixes identified by `diagnostics`
- One diagnostic ID per call; call repeatedly for multiple issues

---

## Common Workflows

### 1. Build-fail-fix loop (most common)
```
1. dotnet build → CS1061 on HttpClient
2. get_completions(file="...", typeName="HttpClient")  # see actual members
3. Fix the call to use the correct member
4. dotnet build → success
```

### 2. Semantic rename
```
1. rename(symbol="GetById", newName="FindByIdAsync", file="...", dryRun=true)  # preview
2. rename(symbol="GetById", newName="FindByIdAsync", file="...")               # apply
3. dotnet build                                                                 # verify
```

### 3. Bulk structural transform
```
1. transform(file="src/**/*.cs", from="{obj}.GetById({id})", to="{obj}.FindByIdAsync({id})", dryRun=true)
2. transform(file="src/**/*.cs", from="{obj}.GetById({id})", to="{obj}.FindByIdAsync({id})")
3. dotnet build
```

### 4. Fix code style issues
```
1. diagnostics(file="...", severity="warning")          # find IDE*/CA* codes
2. apply_fix(file="...", diagnosticId="IDE0008", dryRun=true)  # preview
3. apply_fix(file="...", diagnosticId="IDE0008")               # apply
```

### 5. Check impact before refactoring
```
1. find_references(symbol="IUserRepository", kind="implementations")
2. find_references(symbol="GetById", kind="callers")
3. Decide on approach, then transform/rename as needed
```

---

## Tips

- **Always `dryRun=true` first** for `rename`, `transform`, and `apply_fix`.
- **Cold starts:** The first call that loads an MSBuildWorkspace takes 10-30s. Subsequent calls use the cache.
- **Ambiguous symbols:** If `find_references` or `rename` returns candidates, re-call with the fully qualified name.
- **Git safety:** `apply_fix`, `transform`, and `rename` warn when uncommitted changes exist.
- **Pagination:** Search tools return `totalMatches`, `returned`, and `hasMore`. Use `offset` to page through.
- **`{placeholder}` limitations:** Matches a single expression only — cannot match argument lists or identifiers.
