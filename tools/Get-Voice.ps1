# Installs a voice that reads a storyboard's `voice` lines. It runs on this machine; no text is sent anywhere.
#
# Usage: pwsh tools/Get-Voice.ps1 [kokoro|qwen] [-Destination <dir>]
#   default destination: %LOCALAPPDATA%\Ripresa\voice   (another one: set RIPRESA_VOICE to it)
#
# kokoro (the default): quick. The Kokoro model (Apache-2.0) and sherpa-onnx (Apache-2.0), the program
#   that speaks with it: a download of about 360 MB. sherpa-onnx stays at 1.13.8: from 2.0 on, a word that
#   is not in the model's word list (a product's name, "CSV") is left out of the speech.
# qwen: more fluent, `narrator aiden` or `narrator ryan`. Qwen3-TTS 0.6B (Apache-2.0) with a Python of its
#   own: about 3.6 GB on disk. Without a graphics card it needs 10 to 20 times as long as the speech lasts.
#
# Programs and models are used only if they are the very files named here; the Python packages are
# those of qwen-requirements.txt.

param(
    [ValidateSet('kokoro', 'qwen')][string]$Voice = 'kokoro',
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'Ripresa\voice')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$releases = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'
$parts = @(
    @{ Name = 'program'; Url = "$releases/v1.13.8/sherpa-onnx-v1.13.8-win-x64-shared-MT-Release.tar.bz2"
       Sha256 = '6dffdc715a4465b989446a6105265d2cb345e7101591a17d35534b6758f6e8df' }
    @{ Name = 'model'; Url = "$releases/tts-models/kokoro-multi-lang-v1_0.tar.bz2"
       Sha256 = '60703707bc05ccd48d60e1eb723f38b07d6e474795a0b6a588d7220400e0f7a4' }
)

$tar = Join-Path $env:SystemRoot 'System32\tar.exe'   # the tar of Windows reads C:\ paths, that of Git does not
New-Item -ItemType Directory -Force $Destination | Out-Null

if ($Voice -eq 'qwen') {
    $qwen = Join-Path $Destination 'qwen'
    $model = Join-Path $qwen 'model'
    $python = Join-Path $qwen 'venv\Scripts\python.exe'
    $work = Join-Path $qwen 'install'   # needed while installing only
    New-Item -ItemType Directory -Force $work, (Join-Path $model 'speech_tokenizer') | Out-Null

    $env:UV_CACHE_DIR = Join-Path $work 'cache'
    $env:UV_PYTHON_INSTALL_DIR = Join-Path $qwen 'python'
    $zip = Join-Path $work 'uv.zip'
    Invoke-WebRequest 'https://github.com/astral-sh/uv/releases/download/0.14.0/uv-x86_64-pc-windows-msvc.zip' -OutFile $zip
    if ((Get-FileHash $zip).Hash -ne '4599e5fcab7f4eb1c1524c2ead0a95f825971b5d32015cdc22477193b4b7e27f') { throw 'uv is not the file it was. Nothing of it was used.' }
    Expand-Archive $zip (Join-Path $work 'uv') -Force
    $uv = (Get-ChildItem (Join-Path $work 'uv') -Recurse -Filter uv.exe)[0].FullName

    Write-Host 'packages: installing'
    if (-not (Test-Path $python)) {
        & $uv venv --python 3.12.16 --managed-python (Join-Path $qwen 'venv')
        if ($LASTEXITCODE -ne 0) { throw 'could not install Python' }
    }
    & $uv pip install --python $python --no-deps --index-strategy unsafe-best-match -r (Join-Path $PSScriptRoot 'qwen-requirements.txt')
    if ($LASTEXITCODE -ne 0) { throw 'could not install the packages' }

    # The model itself comes last: Ripresa takes the voice for installed when it is there.
    $files = [ordered]@{
        'config.json'                              = '81aca2b6fac304944d8acf345272d8a9a727d5fc2e2e66b222ab4729340c7455'
        'generation_config.json'                   = 'f1b90b4513f3b34c62851049e2492d7b4c5940daf1276f89c82b8ef04127f3aa'
        'merges.txt'                               = '599bab54075088774b1733fde865d5bd747cbcc7a547c5bc12610e874e26f5e3'
        'preprocessor_config.json'                 = 'efdde1022ea9d76928bf7a9cd53139138f5ba2e466e837f08f6105ab1af1c119'
        'tokenizer_config.json'                    = 'dc3c31c3bdaedd5016382bb3cbe07323026775ad51f5a4fb564505992ae4a670'
        'vocab.json'                               = 'ca10d7e9fb3ed18575dd1e277a2579c16d108e32f27439684afa0e10b1440910'
        'speech_tokenizer/config.json'             = 'ee65bb901c876664ab8707c487157aa1a6ee57c65969b28fb5ec9dc211e68167'
        'speech_tokenizer/configuration.json'      = '6bc26d64eb5024b4d1dab5a52371958b429256d6c9d59787f1f5294a54e0cebd'
        'speech_tokenizer/preprocessor_config.json' = 'fcb3805e597e786d4067706e602f6688524640f8d3396790e2e09b5942fcbdfb'
        'speech_tokenizer/model.safetensors'       = '836b7b357f5ea43e889936a3709af68dfe3751881acefe4ecf0dbd30ba571258'
        'model.safetensors'                        = 'bc3c7e785eb961179c25450d1acff03f839e0002f2f3a5aeb67b5735c0fa2adb'
    }
    $source = 'https://huggingface.co/Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice/resolve/85e237c12c027371202489a0ec509ded67b5e4b5'
    foreach ($file in $files.Keys) {
        $target = Join-Path $model $file
        if (Test-Path $target) { Write-Host "${file}: already there"; continue }
        Write-Host "${file}: downloading"
        Invoke-WebRequest "$source/$file" -OutFile "$target.new"
        if ((Get-FileHash "$target.new").Hash -ne $files[$file]) { Remove-Item "$target.new"; throw "$file is not the file it was. It was not used." }
        Move-Item "$target.new" $target
    }
    Remove-Item $work -Recurse -Force
    Write-Host "Voice: $qwen"
    return
}

foreach ($part in $parts) {
    $folder = Join-Path $Destination $part.Name
    if (Test-Path $folder) { Write-Host "$($part.Name): already there"; continue }
    $archive = Join-Path $Destination "$($part.Name).tar.bz2"
    $unpacked = "$folder.new"
    try {
        Write-Host "$($part.Name): downloading $($part.Url)"
        Invoke-WebRequest $part.Url -OutFile $archive
        if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $part.Sha256) { throw "$($part.Url) is not the file it was. Nothing of it was used." }
        if (Test-Path $unpacked) { Remove-Item $unpacked -Recurse -Force }
        New-Item -ItemType Directory $unpacked | Out-Null
        & $tar -xf $archive -C $unpacked --strip-components 1
        if ($LASTEXITCODE -ne 0) { throw "could not unpack $archive" }
        Move-Item $unpacked $folder
    }
    finally { if (Test-Path $archive) { Remove-Item $archive } }
}
Write-Host "Voice: $Destination"
