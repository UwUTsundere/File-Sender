param([string]$SdkRoot = $env:ANDROID_SDK_ROOT)
$ErrorActionPreference = 'Stop'
if (-not $SdkRoot) { throw 'Set ANDROID_SDK_ROOT to your Android SDK folder.' }
$sdk = (Resolve-Path $SdkRoot).Path
$androidJar = Join-Path $sdk 'platforms\android-35\android.jar'
$bt = Join-Path $sdk 'build-tools\35.0.0'
foreach ($p in @($androidJar,(Join-Path $bt 'aapt2.exe'),(Join-Path $bt 'd8.bat'),(Join-Path $bt 'zipalign.exe'),(Join-Path $bt 'apksigner.bat'))) { if (-not (Test-Path $p)) { throw "Missing Android build tool: $p" } }
$work = Join-Path $PSScriptRoot 'build'
if (Test-Path $work) { Remove-Item -Recurse -Force -LiteralPath $work }
New-Item -ItemType Directory -Force -Path (Join-Path $work 'classes'),(Join-Path $work 'dex') | Out-Null
$java = Join-Path $PSScriptRoot 'MainActivity.java'
& javac --release 8 -classpath $androidJar -d (Join-Path $work 'classes') $java
if ($LASTEXITCODE -ne 0) { throw 'javac failed.' }
& (Join-Path $bt 'aapt2.exe') link --manifest (Join-Path $PSScriptRoot 'AndroidManifest.xml') -I $androidJar --min-sdk-version 23 --target-sdk-version 28 -o (Join-Path $work 'unsigned.apk')
if ($LASTEXITCODE -ne 0) { throw 'aapt2 failed.' }
$classFiles = Get-ChildItem -LiteralPath (Join-Path $work 'classes') -Filter '*.class' -Recurse | ForEach-Object { $_.FullName }
& (Join-Path $bt 'd8.bat') --lib $androidJar --min-api 23 --output (Join-Path $work 'dex') $classFiles
if ($LASTEXITCODE -ne 0) { throw 'D8 failed.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open((Join-Path $work 'unsigned.apk'),[System.IO.Compression.ZipArchiveMode]::Update)
try { [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $work 'dex\classes.dex'),'classes.dex',[System.IO.Compression.CompressionLevel]::Optimal) | Out-Null } finally { $zip.Dispose() }
$key = Join-Path $work 'filesender-debug.jks'
& keytool -genkeypair -keystore $key -storepass android -keypass android -alias filesender -keyalg RSA -keysize 2048 -validity 10000 -dname 'CN=File Sender, OU=Local, O=File Sender, C=US' -noprompt
if ($LASTEXITCODE -ne 0) { throw 'Signing key generation failed.' }
& (Join-Path $bt 'zipalign.exe') -f -p 4 (Join-Path $work 'unsigned.apk') (Join-Path $work 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw 'zipalign failed.' }
& (Join-Path $bt 'apksigner.bat') sign --ks $key --ks-pass pass:android --key-pass pass:android --out (Join-Path $work 'FileSender.apk') (Join-Path $work 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw 'apksigner failed.' }
& (Join-Path $bt 'apksigner.bat') verify --verbose (Join-Path $work 'FileSender.apk')
Copy-Item -LiteralPath (Join-Path $work 'FileSender.apk') -Destination (Join-Path $PSScriptRoot 'FileSender.apk') -Force
Write-Host "APK created: $(Join-Path $PSScriptRoot 'FileSender.apk')"
