<#
    Rebuilds the Atkins MEP Toolkit after a change. The file to
    double-click is Rebuild.cmd at the top of the repository; it runs this.

      1. Waits for Revit to be closed. Windows will not let the add-in be
         replaced while a Revit has it open.
      2. Gets the latest from GitHub with tools\sync.ps1 - the same as the
         15-minute "ATKINSMEC GitHub sync": it commits this folder's own
         changes first and never overwrites them. If it cannot (offline,
         not on main, a conflict), it builds what is in this folder and
         says so.
      3. Builds all six Revit versions (2022-2027), Release. Each build
         also puts the add-in into %AppData%\Autodesk\Revit\Addins\<ver>,
         so the next Revit opened uses it. Checked by hash, never by the
         build's word.
      4. Makes the installer (build-installer.ps1 -SkipBuild):
         installer\output\AtkinsMEPToolkit-Setup.exe (+ .zip), and a copy
         named with today's date, AtkinsMEPToolkit-Setup-<yyyy-MM-dd>.exe.

    Stops at the first thing that fails and says what. The whole run,
    every build's full output too, is written to
    %AppData%\ATKINSMEC\ATKINSMEC_rebuild_log.txt.

        powershell -NoProfile -ExecutionPolicy Bypass -File tools\rebuild.ps1
            -NoSync       build what is in this folder, do not touch git
            -NoInstaller  build and install on this PC only

    Windows PowerShell 5.1: keep this file ASCII (no BOM means ANSI there)
    and use nothing PowerShell 7 added.
#>

[CmdletBinding()]
param(
    [switch]$NoSync,
    [switch]$NoInstaller
)

$ErrorActionPreference = 'Stop'

$Root     = Split-Path -Parent $PSScriptRoot
$Project  = Join-Path $Root 'ATKINSMEC\ATKINSMEC.csproj'
$Versions = @('2022', '2023', '2024', '2025', '2026', '2027')
$Started  = Get-Date

$LogDir = Join-Path $env:APPDATA 'ATKINSMEC'
New-Item -ItemType Directory -Force $LogDir | Out-Null
$LogFile = Join-Path $LogDir 'ATKINSMEC_rebuild_log.txt'
[System.IO.File]::WriteAllText($LogFile, "Atkins MEP Toolkit rebuild, $($Started.ToString('yyyy-MM-dd HH:mm:ss'))`r`n")

# ----------------------------------------------------------------------
# Screen and log

function Log([string[]]$lines) {
    if ($lines) { [System.IO.File]::AppendAllText($LogFile, (($lines -join "`r`n") + "`r`n")) }
}

function Say([string]$text, [string]$colour = 'Gray', [switch]$NoNewline) {
    if ($NoNewline) { Write-Host $text -ForegroundColor $colour -NoNewline }
    else { Write-Host $text -ForegroundColor $colour }
    Log $text
}

function Title([string]$text) {
    try { $Host.UI.RawUI.WindowTitle = "Atkins MEP Toolkit rebuild - $text" } catch { }
}

function Fail([string]$reason) {
    Title 'FAILED'
    Say ''
    Say '  ==================================================' Red
    Say "  REBUILD FAILED: $reason" Red
    Say '  ==================================================' Red
    Say ''
    Say "  Full log: $LogFile" Gray
    Say '  Nothing after this step was done.' Gray
    Say ''
    exit 1
}

# A native command's output, every line as text. Windows PowerShell turns
# a line on stderr into an error, and with 'Stop' that would end the script.
# $LASTEXITCODE is the command's afterwards.
function Run([string]$exe, [string[]]$arguments) {
    $ErrorActionPreference = 'Continue'
    & $exe @arguments 2>&1 | ForEach-Object { "$_" }
}

# A PowerShell script run here, everything it shows as lines of text -
# kept as they come, so a script that throws still leaves what it said
function Capture([scriptblock]$run, $lines) {
    & $run *>&1 | ForEach-Object { "$_" -split "`r?`n" } | ForEach-Object { $lines.Add($_) }
}

# The lines of a build's output worth showing: its errors, each once,
# without the project path MSBuild adds at the end
function ErrorsIn([string[]]$out) {
    $errors = $out |
        Where-Object { $_ -match '\berror [A-Z]+[0-9]+' } |
        ForEach-Object { ($_ -replace '\s+\[[^\]]*\]\s*$', '').Replace($Root + [System.IO.Path]::DirectorySeparatorChar, '').Trim() } |
        Select-Object -Unique
    if (-not $errors) { $errors = $out | Select-Object -Last 25 }
    return $errors
}

Title 'starting'
Say ''
Say '  Atkins MEP Toolkit - rebuild' White
Say "  $Root" DarkGray
Say ''

# ----------------------------------------------------------------------
# What it needs

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Fail 'the .NET SDK is not installed (no "dotnet" command). Install the .NET 10 SDK from https://dotnet.microsoft.com/download and run this again.'
}

if (-not (Test-Path $Project)) {
    Fail "the project is not here: $Project"
}

# ----------------------------------------------------------------------
# 1. Revit closed

$RevitOpen = $false

while (Get-Process -Name 'Revit' -ErrorAction SilentlyContinue) {
    Title 'close Revit'
    Say '  Revit is open. Close every Revit window first.' Yellow
    $answer = Read-Host '  Then press Enter  (C = carry on anyway, Q = stop)'
    Log "  > $answer"

    if ($answer -match '^\s*[qQ]') {
        Title 'stopped'
        Say ''
        Say '  Stopped. Nothing was built or changed.' Yellow
        Say ''
        exit 1
    }

    if ($answer -match '^\s*[cC]') {
        $RevitOpen = $true
        Say '  Carrying on. The Revit that is open keeps the old add-in;' Yellow
        Say '  the installer is still made correctly.' Yellow
        break
    }
}

if (-not $RevitOpen) { Say '  Revit is closed.' Green }

# ----------------------------------------------------------------------
# 2. The latest from GitHub

Say ''

if ($NoSync) {
    Say '  Not getting the latest from GitHub (-NoSync).' Yellow
}
else {
    Title 'getting the latest from GitHub'
    Say '  Getting the latest from GitHub ...' White

    $sync = Join-Path $Root 'tools\sync.ps1'
    $syncOut = New-Object System.Collections.Generic.List[string]
    $syncCode = 1

    try {
        Capture { & $sync } $syncOut
        $syncCode = $LASTEXITCODE
    }
    catch {
        $syncOut.Add("$_")
        $syncCode = 1
    }

    Log $syncOut

    # Its lines start with a date and time; the screen does not need them
    $shown = $syncOut |
        ForEach-Object { $_ -replace '^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\s+', '' } |
        Where-Object { $_.Trim() }

    if ($syncCode -eq 0) {
        $shown | ForEach-Object { Say "    $_" Gray }
    }
    else {
        $shown | ForEach-Object { Say "    $_" Yellow }
        Say '  Could not get the latest - building what is in this folder.' Yellow
    }
}

# Which code is being built
if (Get-Command git -ErrorAction SilentlyContinue) {
    $branch = Run 'git' @('-C', $Root, 'rev-parse', '--abbrev-ref', 'HEAD') | Select-Object -First 1
    $commit = Run 'git' @('-C', $Root, 'log', '-1', '--date=format:%Y-%m-%d %H:%M', '--format=%h  %ad  %s') | Select-Object -First 1
    $dirty  = @(Run 'git' @('-C', $Root, 'status', '--porcelain') | Where-Object { $_ }).Count

    if ($LASTEXITCODE -eq 0 -and $commit) {
        Say ''
        Say "  Building $branch  $commit" White
        if ($dirty -gt 0) { Say "  plus $dirty changed file(s) not committed yet" Yellow }
    }
}

# ----------------------------------------------------------------------
# 3. Build and install every version

Say ''
Say '  Building (each build also updates the add-in on this PC):' White

$n = 0

foreach ($version in $Versions) {
    $n++
    Title "building Revit $version ($n of $($Versions.Count))"
    Say "    Revit $version ... " Gray -NoNewline

    $t = Get-Date
    $out = Run 'dotnet' @('build', $Project, '-c', 'Release', "-p:RevitVersion=$version", '--nologo', '-v', 'minimal')
    $code = $LASTEXITCODE
    $seconds = [math]::Round(((Get-Date) - $t).TotalSeconds)

    Log "---- dotnet build, Revit $version, exit code $code, $seconds s ----"
    Log $out

    if ($code -ne 0) {
        Say 'FAILED' Red
        Say ''
        ErrorsIn $out | ForEach-Object { Say "    $_" Red }
        Fail "Revit $version did not build (errors above)."
    }

    Say "ok ($seconds s)" Green
}

# Did each one reach Revit? A locked DLL is only a warning in the build.
Say ''
Say '  Add-in on this PC:' White

$notUpdated = @()

foreach ($version in $Versions) {
    $built     = Join-Path $Root "ATKINSMEC\bin\Release\$version\ATKINSMEC.dll"
    $installed = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$version\ATKINSMEC.dll"
    $hasRevit  = $env:ProgramFiles -and (Test-Path (Join-Path $env:ProgramFiles "Autodesk\Revit $version\Revit.exe"))

    $same = $false
    try {
        $same = (Test-Path $built -PathType Leaf) -and (Test-Path $installed -PathType Leaf) -and
                ((Get-FileHash $built).Hash -eq (Get-FileHash $installed).Hash)
    }
    catch { }

    if ($same) {
        if ($hasRevit) { Say "    Revit $version  updated" Green }
        else { Say "    Revit $version  updated (this Revit is not on this PC)" DarkGray }
    }
    elseif ($hasRevit) {
        Say "    Revit $version  NOT updated - was Revit $version open?" Red
        $notUpdated += $version
    }
    else {
        Say "    Revit $version  not updated (this Revit is not on this PC)" DarkGray
    }
}

# ----------------------------------------------------------------------
# 4. The installer

$finalExe = $null

if ($NoInstaller) {
    Say ''
    Say '  No installer made (-NoInstaller).' Yellow
}
else {
    Title 'making the installer'
    Say ''
    Say '  Making the installer ... ' White -NoNewline

    $installerOut = New-Object System.Collections.Generic.List[string]
    $failed = $null

    try {
        Capture { & (Join-Path $Root 'build-installer.ps1') -SkipBuild } $installerOut
    }
    catch {
        $failed = "$_"
    }

    Log '---- build-installer.ps1 -SkipBuild ----'
    Log $installerOut

    if ($failed) {
        Say 'FAILED' Red
        Say ''
        ErrorsIn $installerOut | ForEach-Object { Say "    $_" Red }
        Fail "the installer was not made: $failed"
    }

    $exe = Join-Path $Root 'installer\output\AtkinsMEPToolkit-Setup.exe'

    if (-not (Test-Path $exe)) {
        Say 'FAILED' Red
        Fail "the installer build said ok, but $exe is not there."
    }

    $finalExe = Join-Path $Root ('installer\output\AtkinsMEPToolkit-Setup-' + $Started.ToString('yyyy-MM-dd') + '.exe')
    Copy-Item $exe $finalExe -Force

    Say 'ok' Green
}

# ----------------------------------------------------------------------
# Done

$minutes = [math]::Round(((Get-Date) - $Started).TotalMinutes, 1)

Say ''

if ($notUpdated.Count -gt 0) {
    Title 'done, Revit not updated'
    Say '  ==================================================' Yellow
    Say "  BUILT, BUT REVIT $($notUpdated -join ', ') STILL HAS THE OLD ADD-IN" Yellow
    Say '  Close Revit and run Rebuild.cmd again.' Yellow
    Say '  ==================================================' Yellow
}
else {
    Title 'done'
    Say '  ==================================================' Green
    Say "  DONE in $minutes min. Open Revit to use the new add-in." Green
    Say '  ==================================================' Green
}

if ($finalExe) {
    Say ''
    Say '  Installer, to give to others:' White
    Say "    $finalExe" White
    Say "    (also installer\output\AtkinsMEPToolkit-Setup.exe and .zip)" DarkGray
}

Say ''
Say "  Log: $LogFile" DarkGray
Say ''

exit 0
