# Downloads whisper-cli and the candidate ggml models for the asrbench harness.
# Dev box only. Nothing here is vendored into the plugin - see agentic/plans/IDEA-ASR.md.

[CmdletBinding()]
param(
    [string] $Tag = 'b5127',
    [string[]] $Models = @('tiny.en', 'base.en', 'small.en', 'base', 'large-v3-turbo-q5_0'),
    [string] $CacheRoot,
    [switch] $BinaryOnly
)

$ErrorActionPreference = 'Stop'

# Cache outside the repo by default. Override with -CacheRoot or ASRBENCH_CACHE.
if (-not $CacheRoot) {
    $CacheRoot = if ($env:ASRBENCH_CACHE) { $env:ASRBENCH_CACHE }
                 else { Join-Path $env:LOCALAPPDATA 'autosubsync-asrbench' }
}

$binDir = Join-Path $CacheRoot 'bin'
$modelDir = Join-Path $CacheRoot 'models'
Write-Host "cache: $CacheRoot"

# Upstream's own SHA-1 per model, quoted from whisper.cpp models/README.md.
# ! A short download reports success. Verify or the benchmark measures a truncated model.
$ModelSha1 = @{
    'tiny'                = 'bd577a113a864445d4c299885e0cb97d4ba92b5f'
    'tiny.en'             = 'c78c86eb1a8faa21b369bcd33207cc90d64ae9df'
    'base'                = '465707469ff3a37a2b9b8d8f89f2f99de7299dac'
    'base.en'             = '137c40403d78fd54d454da0f9bd998f78703390c'
    'small'               = '55356645c2b361a969dfd0ef2c5a50d530afd8d5'
    'small.en'            = 'db8a495a91d927739e50b3fc1cc4c6b8f6c2d022'
    'medium'              = 'fd9727b6e1217c2f614f9b698455c4ffd82463b4'
    'medium.en'           = '8c30f0e44ce9560643ebd10bbe50cd20eafd3723'
    'large-v3'            = 'ad82bf6a9043ceed055076d0fd39f5f186ff8062'
    'large-v3-q5_0'       = 'e6e2ed78495d403bef4b7cff42ef4aaadcfea8de'
    'large-v3-turbo'      = '4af2b29d7ec73d781377bfd1758ca957a807e941'
    'large-v3-turbo-q5_0' = 'e050f7970618a659205450ad97eb95a18d69c9ee'
}

New-Item -ItemType Directory -Force -Path $binDir, $modelDir | Out-Null

function Get-File {
    param([string] $Uri, [string] $OutFile, [string] $Label)

    if (Test-Path $OutFile) {
        $mb = [math]::Round((Get-Item $OutFile).Length / 1MB, 1)
        Write-Host "  have  $Label ($mb MB)"
        return
    }

    Write-Host "  fetch $Label ..."
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Invoke-WebRequest -Uri $Uri -OutFile $OutFile -UseBasicParsing
    $sw.Stop()
    $mb = [math]::Round((Get-Item $OutFile).Length / 1MB, 1)
    Write-Host "  done  $Label ($mb MB in $([math]::Round($sw.Elapsed.TotalSeconds,1))s)"
}

Write-Host "whisper-cli $Tag"
$zip = Join-Path $binDir "whisper-bin-x64-$Tag.zip"
Get-File -Uri "https://github.com/ggml-org/whisper.cpp/releases/download/$Tag/whisper-bin-x64.zip" `
         -OutFile $zip -Label 'whisper-bin-x64.zip'

$cli = Join-Path $binDir 'Release\whisper-cli.exe'
if (-not (Test-Path $cli)) {
    Expand-Archive -Path $zip -DestinationPath $binDir -Force
}

if (-not (Test-Path $cli)) {
    throw "whisper-cli.exe not found after extracting $zip"
}

# Hashes are recorded so a rerun can prove it measured the same bytes.
$cliHash = (Get-FileHash -Algorithm SHA256 -Path $cli).Hash
Write-Host "  whisper-cli.exe sha256 $cliHash"

if ($BinaryOnly) { return }

Write-Host ''
Write-Host 'models'
$manifest = @()
foreach ($m in $Models) {
    $file = Join-Path $modelDir "ggml-$m.bin"
    $uri = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-$m.bin"
    $want = $ModelSha1[$m]

    if (-not $want) {
        Write-Warning "no published SHA-1 for '$m' - cannot verify, skipping"
        continue
    }

    $ok = $false
    foreach ($attempt in 1..3) {
        Get-File -Uri $uri -OutFile $file -Label "ggml-$m.bin"

        $got = (Get-FileHash -Algorithm SHA1 -Path $file).Hash
        if ($got -ieq $want) { $ok = $true; break }

        Write-Warning ("  ggml-$m.bin FAILED verification (attempt $attempt): " +
                       "got $($got.ToLower()), want $want - refetching")
        Remove-Item $file -Force
    }

    if (-not $ok) { throw "ggml-$m.bin could not be verified after 3 attempts" }
    Write-Host "  ok    ggml-$m.bin sha1 matches upstream"

    $manifest += [pscustomobject]@{
        model  = $m
        path   = $file
        bytes  = (Get-Item $file).Length
        sha1   = $want
        sha256 = (Get-FileHash -Algorithm SHA256 -Path $file).Hash
    }
}

$manifest | Select-Object model, bytes, sha256 | Format-Table -AutoSize
$manifest | ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 (Join-Path $CacheRoot 'models.json')
Write-Host "wrote $(Join-Path $CacheRoot 'models.json')"
