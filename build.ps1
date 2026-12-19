<#
.SYNOPSIS
  Builds AutoRetargetter (app + CLI) into out\app, optionally tests, runs or packages it.

.EXAMPLE
  .\build.ps1                 # Release build into out\app
  .\build.ps1 -Run            # build, then start the app
  .\build.ps1 -Test           # run the unit tests first
  .\build.ps1 -Zip 0.3.0      # also make out\AutoRetargetter-v0.3.0-win-x64.zip
  .\build.ps1 -Kill -Run      # close a running copy from out\app first (it locks the DLLs)
#>
param(
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release',
    [string] $Output,
    [switch] $Test,
    [switch] $Run,
    [string] $Zip,
    [switch] $Kill
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $Output) { $Output = Join-Path $root 'out\app' }
$Output = [IO.Path]::GetFullPath($Output)
$exe = Join-Path $Output 'AutoRetargetter.App.exe'

function Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'dotnet not found. Install the .NET 9 SDK: https://dotnet.microsoft.com/download/dotnet/9.0'
}

# A running copy from the output folder locks its DLLs and the build would fail.
$running = @(Get-Process -Name 'AutoRetargetter.App' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($Output, [StringComparison]::OrdinalIgnoreCase) })
if ($running.Count -gt 0) {
    if (-not $Kill) {
        Write-Host "AutoRetargetter is running from $Output. Close it, or run again with -Kill (unsaved changes are lost)." -ForegroundColor Yellow
        exit 1
    }
    Step 'Closing the running app'
    $running | ForEach-Object { $_.CloseMainWindow() | Out-Null }
    $running | ForEach-Object { if (-not $_.WaitForExit(5000)) { Stop-Process -Id $_.Id -Force } }
}

Push-Location $root
try {
    if ($Test) {
        Step 'Unit tests'
        dotnet test tests\AutoRetargetter.Tests -c $Configuration --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }

    Step "Building ($Configuration) -> $Output"
    dotnet publish src\AutoRetargetter.App\AutoRetargetter.App.csproj -c $Configuration -r win-x64 --self-contained false -o $Output --nologo
    if ($LASTEXITCODE -ne 0) { throw 'App build failed.' }
    dotnet publish src\AutoRetargetter.Cli -c $Configuration -r win-x64 --self-contained false -o $Output --nologo
    if ($LASTEXITCODE -ne 0) { throw 'CLI build failed.' }
    Write-Host "Built: $exe" -ForegroundColor Green

    if ($Zip) {
        $zipPath = Join-Path $root "out\AutoRetargetter-v$Zip-win-x64.zip"
        Step "Packaging $zipPath"
        if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
        # No debug symbols in the package.
        $files = Get-ChildItem $Output -Recurse -File | Where-Object { $_.Extension -ne '.pdb' }
        $staging = Join-Path ([IO.Path]::GetTempPath()) ("ar-zip-" + [Guid]::NewGuid().ToString('N'))
        foreach ($f in $files) {
            $dest = Join-Path $staging $f.FullName.Substring($Output.Length).TrimStart('\')
            New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
            Copy-Item $f.FullName $dest
        }
        Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zipPath
        Remove-Item $staging -Recurse -Force
        Write-Host "Package: $zipPath" -ForegroundColor Green
    }

    if ($Run) {
        Step 'Starting the app'
        Start-Process $exe -WorkingDirectory $Output
    }
}
finally { Pop-Location }
