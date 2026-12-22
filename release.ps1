<#
  Builds a release of RL Launcher and (optionally) publishes it on GitHub.

    .\release.ps1 -Version 1.1.0            # build only: bumps <Version>, publishes, writes the .sha256
    .\release.ps1 -Version 1.1.0 -Upload    # the same, then creates the GitHub release (needs the "gh" CLI, logged in)

  Result: release\RL-Launcher.exe and release\RL-Launcher.exe.sha256
  The release tag is v<Version>; the launcher compares it with the version inside the exe.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [switch]$Upload
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3" }

$project = Join-Path $PSScriptRoot 'RLLauncher.csproj'
$text = [IO.File]::ReadAllText($project)
$text = [regex]::Replace($text, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($project, $text, (New-Object Text.UTF8Encoding($false)))

$out = Join-Path $PSScriptRoot 'release'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish $project -c Release -r win-x64 -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$publishedExe = Join-Path $out 'RL Launcher.exe'
$exe = Join-Path $out 'RL-Launcher.exe'
Move-Item -LiteralPath $publishedExe -Destination $exe
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $out
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NOTICE') -Destination $out
$license = Join-Path $out 'LICENSE'
$notice = Join-Path $out 'NOTICE'
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash
$shaFile = "$exe.sha256"
# UTF-8 without a BOM, hash first: that is what the launcher reads.
[IO.File]::WriteAllText($shaFile, "$hash  RL-Launcher.exe`n", (New-Object Text.UTF8Encoding($false)))
Write-Host "Built $exe"
Write-Host "SHA-256 $hash"

if ($Upload) {
    gh release create "v$Version" $exe $shaFile $license $notice `
        --repo "distresss/R_L_L" `
        --title "v$Version" `
        --generate-notes

    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
    Write-Host "Released v$Version"
}
else {
    Write-Host "Not uploaded. Add -Upload to publish, or attach both files to a GitHub release by hand (tag v$Version)."
}
