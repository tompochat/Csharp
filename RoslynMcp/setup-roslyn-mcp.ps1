<#
.SYNOPSIS
    Deploys Roslyn MCP rules, agent instructions, and MCP configuration to a target C# project.

.DESCRIPTION
    Publishes the RoslynMcp.Server binary (Release) when missing, stale, or forced, then copies:
      - .cursor/rules/roslyn-mcp.mdc   (Cursor trigger rules)
      - CLAUDE.md                       (Claude Code instructions)
      - docs/opencode-instructions.md   (OpenCode instructions)
      - .mcp.json                       (MCP server connection config)
    Existing files are skipped or appended safely where appropriate, and .mcp.json is merged
    without overwriting unrelated MCP server entries.

.PARAMETER TargetProject
    Path to the root directory of the target C# project.

.PARAMETER ForcePublish
    Forces a fresh dotnet publish even when an existing binary is present.

.EXAMPLE
    .\setup-roslyn-mcp.ps1 -TargetProject "C:\Source\MyApp"

.EXAMPLE
    .\setup-roslyn-mcp.ps1 -TargetProject "C:\Source\MyApp" -ForcePublish
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$TargetProject,

    [switch]$ForcePublish
)

$ErrorActionPreference = "Stop"
$scriptRoot = $PSScriptRoot
$serverProject = Join-Path $scriptRoot "src\RoslynMcp.Server\RoslynMcp.Server.csproj"
$publishDir = Join-Path $scriptRoot "src\RoslynMcp.Server\bin\Release\net8.0"
$serverExe = Join-Path $publishDir "RoslynMcp.Server.exe"
$validationGuide = Join-Path $scriptRoot "docs\validation-guide.md"
$requiredSdkMajor = 8

$created = @()
$skipped = @()
$updated = @()

function Test-DotnetAvailable {
    $dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnetCommand) {
        Write-Error "The .NET SDK was not found in PATH. Install the .NET 8 SDK and try again."
        exit 1
    }
}

function Get-DotnetSdkVersion {
    $version = & dotnet --version
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($version)) {
        Write-Error "Unable to determine the installed .NET SDK version. Run 'dotnet --version' manually and confirm .NET 8 is installed."
        exit 1
    }

    try {
        return [Version]$version.Trim()
    } catch {
        Write-Error "Unexpected 'dotnet --version' output: $version"
        exit 1
    }
}

function Assert-DotnetSdk {
    $sdkVersion = Get-DotnetSdkVersion
    if ($sdkVersion.Major -lt $requiredSdkMajor) {
        Write-Error "Roslyn MCP requires the .NET $requiredSdkMajor SDK or newer. Detected: $sdkVersion"
        exit 1
    }

    Write-Host "[check] Using .NET SDK $sdkVersion" -ForegroundColor Green
}

function Test-PublishOutputStale {
    param(
        [string]$OutputPath
    )

    if (-not (Test-Path $OutputPath -PathType Leaf)) {
        return $true
    }

    $outputTime = (Get-Item $OutputPath).LastWriteTimeUtc
    $sourceRoots = @(
        (Join-Path $scriptRoot "src\RoslynMcp.Server"),
        (Join-Path $scriptRoot "src\RoslynMcp.Core")
    )

    foreach ($root in $sourceRoots) {
        if (-not (Test-Path $root -PathType Container)) {
            continue
        }

        $newerInput = Get-ChildItem -Path $root -Recurse -File | Where-Object {
            $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and
            $_.Extension -in @(".cs", ".csproj", ".props", ".targets", ".json", ".config") -and
            $_.LastWriteTimeUtc -gt $outputTime
        } | Select-Object -First 1

        if ($newerInput) {
            return $true
        }
    }

    return $false
}

function Publish-Server {
    param(
        [string]$ProjectPath,
        [string]$OutputDirectory
    )

    Write-Host "[build] Publishing RoslynMcp.Server (Release)..."
    & dotnet publish $ProjectPath -c Release --no-restore -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[build] Initial publish failed, retrying with restore..." -ForegroundColor Yellow
        & dotnet publish $ProjectPath -c Release -o $OutputDirectory
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Failed to publish RoslynMcp.Server."
            exit 1
        }
    }

    Write-Host "[build] Published to $OutputDirectory" -ForegroundColor Green
}

function Set-McpConfig {
    param(
        [string]$DestinationPath,
        [string]$CommandPath
    )

    $config = $null
    $existingContent = $null
    $rootMap = @{}
    $action = "create"

    if (Test-Path $DestinationPath -PathType Leaf) {
        try {
            $existingContent = Get-Content $DestinationPath -Raw
            $config = $existingContent | ConvertFrom-Json
        } catch {
            Write-Error "Existing .mcp.json is not valid JSON: $DestinationPath"
            exit 1
        }

        if (-not ($config -is [psobject])) {
            Write-Error "Existing .mcp.json must contain a JSON object at the root: $DestinationPath"
            exit 1
        }

        foreach ($property in $config.PSObject.Properties) {
            if ($property.Name -ne "mcpServers") {
                $rootMap[$property.Name] = $property.Value
            }
        }

        $action = "update"
    }

    $serverMap = @{}
    if ($config.PSObject.Properties.Name -contains "mcpServers" -and $null -ne $config.mcpServers) {
        if (-not ($config.mcpServers -is [psobject])) {
            Write-Error "Existing .mcp.json has an invalid 'mcpServers' value. Expected a JSON object."
            exit 1
        }

        foreach ($property in $config.mcpServers.PSObject.Properties) {
            $serverMap[$property.Name] = $property.Value
        }
    }

    $existingRoslyn = $null
    if ($serverMap.ContainsKey("roslyn")) {
        $existingRoslyn = $serverMap["roslyn"]
    }

    $newRoslyn = [pscustomobject]@{
        type = "stdio"
        command = $CommandPath
    }

    if ($existingRoslyn -is [psobject]) {
        foreach ($property in $existingRoslyn.PSObject.Properties) {
            if (-not ($newRoslyn.PSObject.Properties.Name -contains $property.Name)) {
                $newRoslyn | Add-Member -NotePropertyName $property.Name -NotePropertyValue $property.Value
            }
        }
    }

    $serverMap["roslyn"] = $newRoslyn
    $rootMap["mcpServers"] = $serverMap

    $json = $rootMap | ConvertTo-Json -Depth 10

    if ($action -eq "update" -and $existingContent.Trim() -eq $json.Trim()) {
        $script:skipped += ".mcp.json"
        Write-Host "  [skip] .mcp.json (roslyn server already configured)"
        return
    }

    Set-Content -Path $DestinationPath -Value $json -Encoding UTF8

    if ($action -eq "create") {
        $script:created += ".mcp.json"
        Write-Host "  [create] .mcp.json (pointing to $CommandPath)" -ForegroundColor Green
    } else {
        $script:updated += ".mcp.json"
        Write-Host "  [update] .mcp.json (roslyn server configured)" -ForegroundColor Green
    }
}

# ── Resolve target path ─────────────────────────────────────────────────────

$TargetProject = [System.IO.Path]::GetFullPath($TargetProject)
if (-not (Test-Path $TargetProject -PathType Container)) {
    Write-Error "Target directory does not exist: $TargetProject"
    exit 1
}

Write-Host "`nRoslyn MCP Setup" -ForegroundColor Cyan
Write-Host "Target: $TargetProject`n"

# ── Prerequisites ───────────────────────────────────────────────────────────

Test-DotnetAvailable
Assert-DotnetSdk

# ── Publish server binary ────────────────────────────────────────────────────

if ($ForcePublish) {
    Publish-Server -ProjectPath $serverProject -OutputDirectory $publishDir
} elseif (Test-PublishOutputStale -OutputPath $serverExe) {
    Publish-Server -ProjectPath $serverProject -OutputDirectory $publishDir
} else {
    Write-Host "[build] Server binary is up to date, skipping publish."
}

# ── Helper: copy file with directory creation ────────────────────────────────

function Copy-RuleFile {
    param(
        [string]$SourceRelative,
        [string]$DestRelative,
        [string]$Label
    )
    $src = Join-Path $scriptRoot $SourceRelative
    $dst = Join-Path $TargetProject $DestRelative

    if (-not (Test-Path $src)) {
        Write-Warning "Source file not found: $src"
        return
    }

    $dstDir = Split-Path $dst -Parent
    if (-not (Test-Path $dstDir)) {
        New-Item -ItemType Directory -Path $dstDir -Force | Out-Null
    }

    if (Test-Path $dst) {
        $script:skipped += $Label
        Write-Host "  [skip] $Label (already exists at $DestRelative)"
    } else {
        Copy-Item $src $dst -Force
        $script:created += $Label
        Write-Host "  [create] $Label -> $DestRelative" -ForegroundColor Green
    }
}

# ── 1. Cursor rules ─────────────────────────────────────────────────────────

Write-Host "`n--- Cursor ---"
Copy-RuleFile ".cursor\rules\roslyn-mcp.mdc" ".cursor\rules\roslyn-mcp.mdc" "Cursor rules"

# ── 2. Claude Code instructions ──────────────────────────────────────────────

Write-Host "`n--- Claude Code ---"
$claudeSrc = Join-Path $scriptRoot "CLAUDE.md"
$claudeDst = Join-Path $TargetProject "CLAUDE.md"

if (Test-Path $claudeDst) {
    $existing = Get-Content $claudeDst -Raw
    if ($existing -match "Roslyn MCP Tools") {
        $skipped += "CLAUDE.md"
        Write-Host "  [skip] CLAUDE.md (Roslyn MCP section already present)"
    } else {
        $appendContent = "`n`n" + (Get-Content $claudeSrc -Raw)
        Add-Content -Path $claudeDst -Value $appendContent
        $created += "CLAUDE.md (appended)"
        Write-Host "  [append] CLAUDE.md (appended Roslyn MCP section)" -ForegroundColor Green
    }
} else {
    Copy-Item $claudeSrc $claudeDst -Force
    $created += "CLAUDE.md"
    Write-Host "  [create] CLAUDE.md" -ForegroundColor Green
}

# ── 3. OpenCode instructions ─────────────────────────────────────────────────

Write-Host "`n--- OpenCode ---"
Copy-RuleFile "docs\opencode-instructions.md" "docs\opencode-instructions.md" "OpenCode instructions"

# ── 4. MCP connection config ─────────────────────────────────────────────────

Write-Host "`n--- MCP Config ---"
$mcpDst = Join-Path $TargetProject ".mcp.json"
Set-McpConfig -DestinationPath $mcpDst -CommandPath $serverExe

# ── Summary ──────────────────────────────────────────────────────────────────

Write-Host "`n--- Summary ---" -ForegroundColor Cyan
Write-Host "  Created: $($created.Count) ($($created -join ', '))"
Write-Host "  Updated: $($updated.Count) ($($updated -join ', '))"
Write-Host "  Skipped: $($skipped.Count) ($($skipped -join ', '))"
Write-Host ""
Write-Host "Next: validate the setup with the scenarios in $validationGuide" -ForegroundColor Cyan
Write-Host "Done. The target project is now configured for Roslyn MCP.`n" -ForegroundColor Green
