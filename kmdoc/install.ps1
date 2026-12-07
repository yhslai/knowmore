#Requires -Version 7.0
<#
.SYNOPSIS
    Builds kmdoc (Native AOT) and installs it for the current user.

.DESCRIPTION
    - App (exe + native UI libraries): $AppDir (default %LOCALAPPDATA%\Programs\kmdoc)
    - Command on PATH:                 $BinDir\kmdoc.exe (default ~/.local/bin, already on PATH)
    - Config:                          $ConfigDir\kmdoc.json (default ~/.config/kmdoc), created from
                                       kmdoc.example.json on first install and never overwritten

    A running kmdoc notices the new build and restarts itself, so re-running this script is the
    edit → try loop. -Uninstall removes the app, the PATH command and the login entry (keeps config).
#>
[CmdletBinding()]
param(
    [string]$BinDir = (Join-Path $HOME '.local/bin'),
    [string]$AppDir = (Join-Path $env:LOCALAPPDATA 'Programs/kmdoc'),
    [string]$ConfigDir = (Join-Path $HOME '.config/kmdoc'),
    [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'
$name = 'kmdoc.exe'
$binExe = Join-Path $BinDir $name
$appExe = Join-Path $AppDir $name

# kmdoc.exe is a GUI-subsystem program: PowerShell doesn't wait for it with `&`, so use Start-Process.
function Invoke-Kmdoc($Exe, $Command) {
    if (-not (Test-Path -LiteralPath $Exe)) { return $false }
    (Start-Process -FilePath $Exe -ArgumentList $Command -Wait -PassThru -WindowStyle Hidden).ExitCode -eq 0
}

function Stop-Kmdoc {
    foreach ($exe in $binExe, $appExe) {
        if (Invoke-Kmdoc $exe 'quit') { Start-Sleep -Milliseconds 800; return }
    }
}

# Replaces $Target with $Source. A running exe can't be overwritten on Windows but can be renamed,
# so a busy target (e.g. an editor task running `kmdoc guess`) is moved aside first.
function Install-File($Source, $Target) {
    $dir = Split-Path -Parent $Target
    $leaf = Split-Path -Leaf $Target
    Get-ChildItem -LiteralPath $dir -Filter ".$leaf.*.old" -Force -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue }
    $pending = Join-Path $dir ".$leaf.$([guid]::NewGuid()).tmp"
    Copy-Item -LiteralPath $Source -Destination $pending
    try {
        [System.IO.File]::Move($pending, $Target, $true)
    } catch [System.IO.IOException], [System.UnauthorizedAccessException] {
        [System.IO.File]::Move($Target, (Join-Path $dir ".$leaf.$([guid]::NewGuid()).old"))
        [System.IO.File]::Move($pending, $Target)
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending -Force }
    }
}

# Fills machine-specific values into a fresh config: knowmore's shared docs root and the newest Houdini.
function Initialize-Config($Example, $Target) {
    if (Test-Path -LiteralPath $Target) { return $false }
    $text = Get-Content -LiteralPath $Example -Raw
    $repo = Split-Path -Parent $PSScriptRoot
    $sharedKb = $null
    foreach ($cfg in 'knowmore.config.json', 'knowmore.config.default.json') {
        $p = Join-Path $repo $cfg
        if (Test-Path -LiteralPath $p) {
            $kb = (Get-Content -LiteralPath $p -Raw | ConvertFrom-Json -AsHashtable)['SHARED_KNOWLEDGE_BASE']
            if ($kb) { $sharedKb = $kb.Replace('\', '/') }
        }
    }
    if ($sharedKb) { $text = $text -replace '"vars": \{', "`"vars`": {`n    `"SHARED_KB`": `"$sharedKb`"," }
    $houdini = Get-ChildItem 'C:/Program Files/Side Effects Software' -Directory -ErrorAction SilentlyContinue |
        Where-Object Name -match '^Houdini (\d+(\.\d+)+)$' |
        Sort-Object { [version]($_.Name -replace '^Houdini ', '') } | Select-Object -Last 1
    if ($houdini) { $text = $text -replace 'C:/Program Files/Side Effects Software/Houdini 22\.0\.xxx', $houdini.FullName.Replace('\', '/') }
    New-Item -ItemType Directory -Path (Split-Path -Parent $Target) -Force | Out-Null
    Set-Content -LiteralPath $Target -Value $text -NoNewline
    return $true
}

if ($Uninstall) {
    Stop-Kmdoc
    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'kmdoc' -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $AppDir) { Remove-Item -LiteralPath $AppDir -Recurse -Force }
    if (Test-Path -LiteralPath $binExe) { Remove-Item -LiteralPath $binExe -Force }
    Write-Host "Uninstalled kmdoc (config kept in $ConfigDir)"
    return
}

$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("kmdoc-" + [guid]::NewGuid())
try {
    dotnet publish (Join-Path $PSScriptRoot 'src/Kmdoc/Kmdoc.csproj') -c Release -r win-x64 -o $stage `
        -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed. Needs the .NET 11 SDK and the C++ build tools for Native AOT.' }
    Get-ChildItem -LiteralPath $stage -Filter '*.pdb' | Remove-Item -Force

    $createdConfig = Initialize-Config (Join-Path $PSScriptRoot 'kmdoc.example.json') (Join-Path $ConfigDir 'kmdoc.json')

    # App: libraries first, exe last (a running kmdoc restarts when the exe changes).
    New-Item -ItemType Directory -Path $AppDir -Force | Out-Null
    $files = Get-ChildItem -LiteralPath $stage -File
    foreach ($f in $files | Where-Object Name -ne $name) { Install-File $f.FullName (Join-Path $AppDir $f.Name) }
    Install-File (Join-Path $stage $name) $appExe

    New-Item -ItemType Directory -Path $BinDir -Force | Out-Null
    Install-File (Join-Path $stage $name) $binExe

    # Start it if it isn't running (a running one picks up the new build by itself).
    if (-not (Invoke-Kmdoc $binExe 'ping')) { Start-Process -FilePath $appExe -ArgumentList 'daemon' }

    Write-Host "Installed $appExe"
    Write-Host "Command:  $binExe"
    Write-Host ("Config:   " + (Join-Path $ConfigDir 'kmdoc.json') + $(if ($createdConfig) { ' (created)' } else { ' (kept)' }))
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
