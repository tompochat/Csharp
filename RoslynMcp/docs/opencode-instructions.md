# Roslyn MCP Tools — OpenCode Instructions

When working on C# files, use the Roslyn MCP tools for semantic operations:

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
