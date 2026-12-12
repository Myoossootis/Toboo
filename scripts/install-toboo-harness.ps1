param([string]$HarnessHome = (Join-Path ([Environment]::GetFolderPath('UserProfile')) '.dsh'))
$ErrorActionPreference = 'Stop'
$repositoryPath = Split-Path -Parent $PSScriptRoot
$pluginPath = (Join-Path $repositoryPath 'integrations/toboo-harness/index.mjs').Replace('\','/')
$overlayPath = Join-Path $HarnessHome 'profiles/desktop/cordis.patch.yml'
if (!(Test-Path -LiteralPath $overlayPath)) { throw 'Start DeepSeek Harness once to create its desktop profile.' }
# Parse and hash the same bytes, including any byte-order mark.
$taskOriginal = [IO.File]::ReadAllBytes($overlayPath)
$taskSnapshot = [IO.MemoryStream]::new($taskOriginal, $false)
try {
    $taskOriginalHash = (Get-FileHash -InputStream $taskSnapshot -Algorithm SHA256).Hash
    $taskSnapshot.Position = 0
    $taskReader = [IO.StreamReader]::new($taskSnapshot, [Text.UTF8Encoding]::new($false, $true), $true)
    try {
        $taskText = $taskReader.ReadToEnd()
        $taskEncoding = $taskReader.CurrentEncoding
    }
    finally { $taskReader.Dispose() }
}
finally { $taskSnapshot.Dispose() }
$taskId = 'toboo-companion-bridge'
$taskMatches = [regex]::Matches($taskText, '(?m)^\s*-\s+id:\s*toboo-companion-bridge\s*$')
if ($taskMatches.Count -gt 0) {
    if ($taskMatches.Count -ne 1 -or !$taskText.Contains('name: ' + ($pluginPath | ConvertTo-Json -Compress))) {
        throw 'The toboo bridge ID is occupied or has an unexpected path; no configuration changed.'
    }
    Write-Host 'toboo Harness bridge already installed.'
} else {
    $taskAddition = $taskEncoding.GetBytes("`n- insert:`n    - id: $taskId`n      name: " + ($pluginPath | ConvertTo-Json -Compress) + "`n")
    # Hold the same handle through the check and append. No other writer can replace the file in between.
    $taskOverlay = [IO.File]::Open($overlayPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        if ((Get-FileHash -InputStream $taskOverlay -Algorithm SHA256).Hash -ne $taskOriginalHash) {
            throw 'Harness configuration changed during installation; retry.'
        }
        $taskBackupPath = Join-Path $repositoryPath ('artifacts/harness-install/' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss-fff'))
        New-Item -ItemType Directory -Path $taskBackupPath | Out-Null
        [IO.File]::WriteAllBytes((Join-Path $taskBackupPath 'cordis.patch.yml'), $taskOriginal)
        $taskOverlay.Position = $taskOriginal.Length
        try {
            $taskOverlay.Write($taskAddition, 0, $taskAddition.Length)
            $taskOverlay.Flush($true)
        }
        catch {
            $taskOverlay.SetLength($taskOriginal.Length)
            $taskOverlay.Flush($true)
            throw
        }
    }
    finally { $taskOverlay.Dispose() }
    Write-Host "Installed independent toboo plugin. Backup: $taskBackupPath"
}
$taskPrivatePath = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.toboo-harness'
New-Item -ItemType Directory -Path $taskPrivatePath -Force | Out-Null
$taskIdentity = [Security.Principal.WindowsIdentity]::GetCurrent().Name
& icacls $taskPrivatePath '/inheritance:r' '/grant:r' ($taskIdentity + ':(OI)(CI)F') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not restrict the toboo credential/history directory.' }
Write-Host 'Restart Harness to load the plugin. Trilium entries and global model selections were not changed.'
