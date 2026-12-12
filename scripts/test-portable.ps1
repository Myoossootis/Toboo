param([Parameter(Mandatory = $true)][string]$ZipPath, [int]$CameraIndex = -1, [string]$BaseZipPath, [string]$LcdPort, [switch]$SpeechSelfTest)
$ErrorActionPreference = 'Stop'
$repositoryPath = Split-Path -Parent $PSScriptRoot
$resolvedZip = (Resolve-Path -LiteralPath $ZipPath).Path

function Get-PortableScratchRoot {
    $systemVolume = [IO.Path]::GetPathRoot([Environment]::SystemDirectory)
    $candidates = @()
    if ($env:TEMP -and (Test-Path -LiteralPath $env:TEMP -PathType Container)) {
        $candidates += (Resolve-Path -LiteralPath $env:TEMP).ProviderPath
    }
    $candidates += Join-Path $repositoryPath 'artifacts'
    foreach ($candidate in $candidates) {
        $directory = [IO.DirectoryInfo]::new($candidate)
        $volume = $directory.Root.FullName
        if ($volume -eq $systemVolume -or $volume -notmatch '^[A-Za-z]:[\\/]$') { continue }
        if ([IO.DriveInfo]::new($volume).AvailableFreeSpace -lt 10GB) { continue }
        $ancestor = $directory
        while ($ancestor -and (!$ancestor.Exists -or !($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            $ancestor = $ancestor.Parent
        }
        if (!$ancestor) { return $directory.FullName }
    }
    throw 'Portable tests need a non-system drive with at least 10 GiB free and a direct scratch path.'
}

function Remove-PortableTestDirectory([IO.DirectoryInfo]$Directory, [string]$OwnedPath) {
    $prefix = $OwnedPath + [IO.Path]::DirectorySeparatorChar
    $Directory.Refresh()
    if (!$Directory.Exists -or ($Directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($Directory.FullName -ne $OwnedPath -and !$Directory.FullName.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase))) {
        throw "Refusing to clean unexpected test directory: $($Directory.FullName)"
    }
    foreach ($item in $Directory.GetFileSystemInfos()) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ![IO.Path]::GetFullPath($item.FullName).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean unexpected test item: $($item.FullName)"
        }
        if ($item -is [IO.DirectoryInfo]) {
            Remove-PortableTestDirectory -Directory $item -OwnedPath $OwnedPath
        }
        else { Remove-Item -LiteralPath $item.FullName -Force }
    }
    $Directory.Delete($false) # Only succeeds on an empty directory.
}

function Invoke-PortableCheck([string]$Argument, [string]$WorkingDirectory) {
    $process = Start-Process -FilePath $executable -ArgumentList $Argument -WorkingDirectory $WorkingDirectory -WindowStyle Hidden -PassThru
    try {
        $null = $process.Handle
        if (!$process.WaitForExit(65000)) { throw "Portable test timed out: $Argument" }
        $process.Refresh()
        if ($process.ExitCode -ne 0) {
            $failure = Join-Path $appPath 'diagnostics/startup-error.json'
            $detail = if (Test-Path -LiteralPath $failure -PathType Leaf) {
                ((Get-Content -LiteralPath $failure -Raw | ConvertFrom-Json).error -split '\r?\n')[0]
            }
            throw "Portable test failed ($Argument), exit code $($process.ExitCode). $detail"
        }
    }
    finally {
        try {
            if (!$process.HasExited) {
                if ($PSVersionTable.PSEdition -eq 'Desktop') {
                    & "$env:SystemRoot\System32\taskkill.exe" /PID $process.Id /T /F | Out-Null
                }
                else { $process.Kill($true) }
                if (!$process.WaitForExit(10000)) { throw "Could not stop portable test process $($process.Id)." }
            }
        }
        finally { $process.Dispose() }
    }
}

$scratchRoot = Get-PortableScratchRoot
$testName = 'toboo-portable-' + [Guid]::NewGuid().ToString('N')
$testPath = [IO.Path]::GetFullPath((Join-Path $scratchRoot $testName))
$created = $false
$originalTemp = $env:TEMP
$originalTmp = $env:TMP
$originalTmpDir = $env:TMPDIR
$originalRoot = $env:DOTNET_ROOT
$originalLookup = $env:DOTNET_MULTILEVEL_LOOKUP
$originalPath = $env:PATH
$originalPythonHome = $env:PYTHONHOME
$originalPythonPath = $env:PYTHONPATH
try {
    New-Item -ItemType Directory -Path $testPath | Out-Null
    $created = $true
    $env:TEMP = $env:TMP = $env:TMPDIR = $testPath
    $extractPath = Join-Path $testPath 'package'
    $archive = if ($BaseZipPath) { (Resolve-Path -LiteralPath $BaseZipPath).Path } else { $resolvedZip }
    Expand-Archive -LiteralPath $archive -DestinationPath $extractPath
    $packagePath = (Get-ChildItem -LiteralPath $extractPath -Directory | Select-Object -First 1).FullName
    if ($BaseZipPath) {
        $patchPath = Join-Path $testPath 'patch'
        Expand-Archive -LiteralPath $resolvedZip -DestinationPath $patchPath
        $manifest = Get-Content -LiteralPath (Join-Path $patchPath 'update-manifest.json') -Raw | ConvertFrom-Json
        $base = Get-Content -LiteralPath (Join-Path $packagePath 'build-info.json') -Raw | ConvertFrom-Json
        if ($base.version -ne $manifest.baseVersion -or
            (Get-FileHash -LiteralPath $BaseZipPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $manifest.baseArchiveSha256) {
            throw 'Update does not match the supplied base ZIP.'
        }
        Copy-Item -Path (Join-Path $patchPath '*') -Destination $packagePath -Recurse -Force
        foreach ($file in $manifest.targetFiles) {
            $path = Join-Path $packagePath $file.path
            if (!(Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $file.sha256) {
                throw "Updated installation differs from the full package: $($file.path)"
            }
        }
        Write-Host "PASS: applied $($manifest.baseVersion) -> $($manifest.targetVersion); all target file hashes match."
    }
    $executable = Join-Path $packagePath 'toboo.exe'
    $buildInfo = Get-Content -LiteralPath (Join-Path $packagePath 'build-info.json') -Raw | ConvertFrom-Json
    if ($buildInfo.workingTreeDirty -or $buildInfo.commit -notmatch '^[0-9a-f]{40}$') { throw 'Release must identify a clean source commit.' }
    $appPath = $packagePath
    if ($buildInfo.appDirectory) {
        if ($buildInfo.appDirectory -ne 'app') { throw 'Unexpected portable app directory.' }
        $appPath = Join-Path $packagePath 'app'
        $binaries = @(Get-ChildItem -LiteralPath $packagePath -File | Where-Object { $_.Extension -in '.dll', '.exe' })
        if ($binaries.Count -ne 1 -or $binaries[0].Name -ne 'toboo.exe' -or (Test-Path -LiteralPath (Join-Path $appPath 'toboo.exe'))) {
            throw 'Expected toboo.exe as the only top-level binary and no duplicate launcher.'
        }
    }
    if (Test-Path -LiteralPath (Join-Path $packagePath 'docs/licensing.md')) {
        foreach ($notice in @('LICENSE', 'CITATION.cff')) {
            if (!(Test-Path -LiteralPath (Join-Path $packagePath $notice))) { throw "Missing project attribution file: $notice" }
        }
    }
    foreach ($required in @('README-portable-zh-CN.md', 'docs/harness.md', 'docs/lcd.md')) {
        if (!(Test-Path -LiteralPath (Join-Path $packagePath $required))) { throw "Missing portable documentation: $required" }
    }
    foreach ($required in @('System.IO.Ports.dll', 'firmware/uno_lcd/uno_lcd.ino', 'scripts/install-toboo-harness.ps1', 'integrations/toboo-harness/index.mjs', 'integrations/toboo-harness/engine.mjs', 'integrations/toboo-harness/server.mjs', 'integrations/toboo-harness/lock.mjs')) {
        if (!(Test-Path -LiteralPath (Join-Path $appPath $required))) { throw "Missing packaged feature dependency: $required" }
    }
    $unexpected = @(Get-ChildItem -LiteralPath $packagePath -Recurse -Force -File | Where-Object {
        $_.FullName.Substring($packagePath.Length + 1) -match '^(app[\\/])?(local|hardware|output|data|calibration|tmp|artifacts)[\\/]|(^|[\\/])(connection|client)\.json$|(^|[\\/])AGENTS\.md$|\.local\.json$|\.(wav|pcm|mp3|mp4|avi|jsonl)$'
    })
    if ($unexpected.Count) { throw 'Local-only files found in the portable package.' }
    if (!(Test-Path -LiteralPath (Join-Path $appPath 'scripts/prepare-speech-model.ps1'))) { throw 'Missing speech model repair script.' }
    $speechModel = Get-Content -LiteralPath (Join-Path $appPath 'models/speech/model.json') -Raw | ConvertFrom-Json
    foreach ($model in @($speechModel, $speechModel.vad)) {
        $path = Join-Path $appPath ('models/speech/' + $model.file)
        if (!(Test-Path -LiteralPath $path) -or (Get-Item -LiteralPath $path).Length -ne $model.bytes -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $model.sha256) {
            throw "Packaged speech model failed size/SHA256 verification: $($model.file)"
        }
    }
    foreach ($library in @('whisper.dll', 'ggml-whisper.dll', 'ggml-base-whisper.dll', 'ggml-cpu-whisper.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $appPath "runtimes/win-x64/$library"))) { throw "Missing speech runtime: $library" }
    }
    if ($buildInfo.whisperRuntimePlatform -eq 'win-x64') {
        $otherRuntimes = @(Get-ChildItem -LiteralPath (Join-Path $appPath 'runtimes') -Directory | Where-Object {
            $_.Name -match '^(linux-|macos-|win-(arm64|x86)$)'
        })
        if ($otherRuntimes.Count -or (Test-Path -LiteralPath (Join-Path $appPath 'ggml-metal.metal'))) {
            throw 'Found foreign-platform speech runtimes in the Windows x64 package.'
        }
    }
    Write-Host 'PASS: packaged Whisper/Silero model hashes and CPU runtime files.'
    $depthModel = Get-Content -LiteralPath (Join-Path $appPath 'models/depth/model.json') -Raw | ConvertFrom-Json
    $depthPath = Join-Path $appPath ('models/depth/' + $depthModel.file)
    if (!(Test-Path -LiteralPath $depthPath) -or (Get-Item -LiteralPath $depthPath).Length -ne $depthModel.bytes -or
        (Get-FileHash -LiteralPath $depthPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $depthModel.sha256) {
        throw 'Packaged depth model failed size/SHA256 verification.'
    }
    if (!(Test-Path -LiteralPath (Join-Path $packagePath 'licenses/MiDaS-MIT.txt'))) { throw 'Missing depth model license.' }
    $runtimeConfig = Get-Content -LiteralPath (Join-Path $appPath 'toboo.runtimeconfig.json') -Raw | ConvertFrom-Json
    if (!$runtimeConfig.runtimeOptions.includedFrameworks -or $runtimeConfig.runtimeOptions.framework) {
        throw 'Expected a self-contained runtime configuration.'
    }

    $env:DOTNET_ROOT = Join-Path $testPath 'no-installed-dotnet-here'
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
    $env:PATH = Join-Path $env:SystemRoot 'System32'
    $env:PYTHONHOME = Join-Path $testPath 'wrong-python-home'
    $env:PYTHONPATH = Join-Path $testPath 'wrong-python-modules'
    $uiArguments = if ($CameraIndex -ge 0) { "--smoke-test-ui --camera-index $CameraIndex" } else { '--smoke-test-ui' }
    $checks = @('--self-test', '--serial-runtime-self-test', $uiArguments)
    if ($SpeechSelfTest) {
        $checks += '--speech-self-test'
        if ($buildInfo.appDirectory -eq 'app') { $checks += '--wake-self-test' }
    }
    foreach ($argument in $checks) { Invoke-PortableCheck -Argument $argument -WorkingDirectory $testPath }
    $selfTest = Get-Content -LiteralPath (Join-Path $appPath 'diagnostics/self-test.json') -Raw | ConvertFrom-Json
    $uiTest = Get-Content -LiteralPath (Join-Path $appPath 'diagnostics/ui-smoke-test.json') -Raw | ConvertFrom-Json
    $serialTest = Get-Content -LiteralPath (Join-Path $appPath 'diagnostics/serial-runtime-self-test.json') -Raw | ConvertFrom-Json
    if (!$serialTest.success -or !$serialTest.bundledRuntime -or $serialTest.serialOpened) { throw 'Bundled serial runtime self-test failed.' }
    if (!$selfTest.success -or !$selfTest.faceModelLoaded -or $selfTest.faceDetector -ne 'yunet_2023mar' -or !$selfTest.faceBlankFramePassed -or
        !$selfTest.expressionModelLoaded -or !$selfTest.depthModelLoaded -or !$selfTest.depthInferencePassed -or
        $selfTest.depthPoints -lt 8000 -or !$uiTest.success -or $uiTest.frames -lt 12) { throw 'Portable smoke checks did not pass.' }
    if (!$selfTest.runtimeDirectory.StartsWith($appPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The executable did not use its app-local .NET runtime.'
    }
    foreach ($library in $selfTest.nativeLibraries) {
        if (!$library.path.StartsWith($appPath, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Native dependency was not loaded from the portable directory: $($library.name)"
        }
    }
    $mode = if ($CameraIndex -ge 0) { "physical camera $CameraIndex" } else { 'synthetic scene' }
    Write-Host "PASS: extracted ZIP, app-local $($selfTest.framework), native OpenCV, and $($uiTest.frames) desktop frames from $mode."
    Write-Host 'Actuator output is disabled. Other camera/computer combinations remain unverified.'
    Write-Host 'PASS: bundled servo, face-follow and sensor helper imports with system Python unavailable and hostile Python environment variables.'
    if ($SpeechSelfTest) {
        $speech = Get-Content -LiteralPath (Join-Path $appPath 'diagnostics/speech-self-test.json') -Raw | ConvertFrom-Json
        if (!$speech.success -or $speech.source -ne 'synthetic-chinese-speech' -or $speech.microphoneUsed -or $speech.speakerUsed -or
            $speech.modelRequestsSent -or [string]::IsNullOrWhiteSpace($speech.modulePcmRecognized)) {
            throw 'Packaged synthetic speech recognition checks did not pass.'
        }
        Write-Host 'PASS: synthetic Chinese speech through Windows recognition, local Whisper and synthesis events; no microphone, speaker or model service used.'
    }
    if ($LcdPort) {
        if ($LcdPort -notmatch '^COM[1-9][0-9]*$') { throw 'Specify the confirmed UNO COM port explicitly.' }
        Invoke-PortableCheck -Argument "--lcd-self-test --lcd-port $LcdPort" -WorkingDirectory $appPath
        $lcd = Get-Content -LiteralPath (Join-Path $appPath 'diagnostics/lcd-self-test.json') -Raw | ConvertFrom-Json
        if (!$lcd.success -or !$lcd.nativeSerial -or $lcd.pythonRequired) { throw 'Packaged LCD check did not pass.' }
        Write-Host 'PASS: native LCD handshake and display acknowledgements; no source checkout or Python runtime required.'
    }
}
finally {
    $env:DOTNET_ROOT = $originalRoot
    $env:DOTNET_MULTILEVEL_LOOKUP = $originalLookup
    $env:PATH = $originalPath
    $env:PYTHONHOME = $originalPythonHome
    $env:PYTHONPATH = $originalPythonPath
    $env:TEMP = $originalTemp
    $env:TMP = $originalTmp
    $env:TMPDIR = $originalTmpDir
    if ($created) {
        $resolved = (Resolve-Path -LiteralPath $testPath).ProviderPath
        if ($testName -notmatch '^toboo-portable-[0-9a-f]{32}$' -or $resolved -ne $testPath -or
            $resolved -ne (Join-Path $scratchRoot $testName)) {
            throw "Refusing to clean unexpected portable test workspace: $resolved"
        }
        Remove-PortableTestDirectory -Directory ([IO.DirectoryInfo]::new($resolved)) -OwnedPath $resolved
        if (Test-Path -LiteralPath $testPath) { throw "Portable test cleanup incomplete: $testPath" }
    }
}
