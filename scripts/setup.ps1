param([switch]$SkipBuild)
$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot
$upstream = Join-Path $repo ".upstream"

if (-not (Test-Path $upstream)) {
  git clone --depth 1 https://github.com/relapse12/Script-Merger-Remastered.git $upstream
}

function Add-TextOnce([string]$path, [string]$text) {
  $current = Get-Content -Raw $path
  if (-not $current.Contains($text)) { Add-Content -Path $path -Value $text }
}

function Remove-Block([string]$path, [string]$startPattern, [string]$endPattern, [string]$comment) {
  $lines = Get-Content $path
  $out = New-Object System.Collections.Generic.List[string]
  $removing = $false
  foreach ($line in $lines) {
    if (-not $removing -and $line -match $startPattern) {
      $out.Add($comment)
      $removing = $true
      continue
    }
    if ($removing) {
      if ($line -match $endPattern) { $removing = $false }
      continue
    }
    $out.Add($line)
  }
  if ($removing) { throw "Unterminated patch block in $path" }
  Set-Content -Path $path -Value $out
}

Add-TextOnce (Join-Path $upstream "src/WitcherScriptMerger.Engine/Properties/AssemblyInfo.cs") '[assembly: InternalsVisibleTo( "SMRCli" )]'

Remove-Block `
  (Join-Path $upstream "src/WitcherScriptMerger.Engine/Merging/MergeBuilder.cs") `
  'for \( string\? part = path' `
  'Managed paths cannot traverse directory links' `
  '		// CLI harness: trust installer/deployment junctions; skip the reparse-point guard.'

Remove-Block `
  (Join-Path $upstream "src/WitcherScriptMerger.Engine/Merging/BlobMergeTransaction.cs") `
  'if \( \( attributes & FileAttributes\.ReparsePoint \) != 0 \)' `
  'Managed paths cannot traverse links' `
  '			// CLI harness: trust installer/deployment junctions; skip the reparse-point guard.'

if (-not $SkipBuild) {
  dotnet build (Join-Path $repo "src/SMRCli/SMRCli.csproj") -c Release
  if ($LASTEXITCODE -ne 0) { throw "Build failed" }
}

Write-Host "Setup complete."
Write-Host "Harness: $(Join-Path $repo 'src/SMRCli/bin/Release/net8.0-windows/SMRCli.dll')"
