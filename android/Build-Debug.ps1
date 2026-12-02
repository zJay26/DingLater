[CmdletBinding()]
param(
    [switch]$RunDeviceTests
)

$ErrorActionPreference = "Stop"
$androidRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$repositoryRoot = Split-Path -Parent $androidRoot
$outputRoot = Join-Path $repositoryRoot "BuildOutput"
$apkDirectory = Join-Path $androidRoot "app\build\outputs\apk\debug"
$gradle = if ($env:OS -eq 'Windows_NT') { '.\gradlew.bat' } else { './gradlew' }

Push-Location $androidRoot
try {
    & $gradle testDebugUnitTest lintDebug assembleDebug
    if ($LASTEXITCODE -ne 0) { throw "Android source validation failed with exit code $LASTEXITCODE" }

    if ($RunDeviceTests) {
        & $gradle connectedDebugAndroidTest
        if ($LASTEXITCODE -ne 0) { throw "Android device tests failed with exit code $LASTEXITCODE" }
    }

} finally {
    Pop-Location
}

$metadata = Get-Content -LiteralPath (Join-Path $apkDirectory 'output-metadata.json') -Raw | ConvertFrom-Json
$apk = $metadata.elements | Where-Object type -eq 'SINGLE'
if (@($apk).Count -ne 1 -or !$apk.versionName) { throw "Expected one versioned debug APK." }
$sourceApk = Join-Path $apkDirectory $apk.outputFile
$targetName = "DingLater-android-$($apk.versionName)-debug.apk"
$targetApk = Join-Path $outputRoot $targetName
$checksumPath = "$targetApk.sha256"
$hash = (Get-FileHash -LiteralPath $sourceApk -Algorithm SHA256).Hash.ToLowerInvariant()
$toolsRoot = New-Item -ItemType Directory -Path (Join-Path $repositoryRoot '.tools') -Force
$buildLock = [IO.File]::Open((Join-Path $toolsRoot.FullName 'portable-build.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
    Copy-Item -LiteralPath $sourceApk -Destination $targetApk -Force
    Set-Content -LiteralPath $checksumPath -Value "$hash *$targetName" -Encoding ascii
} finally {
    $buildLock.Dispose()
}

Write-Output "APK: $targetApk"
Write-Output "SHA-256: $hash"
Write-Output "Checksum: $checksumPath"
