# Compiles and runs the platform-independent Android logic checks on the host JVM:
# Config, ImageValidation, Watcher, FolderSource, FtpServer, FtpClient, RemoteSource, PhotoCleaner, StartMotion, QrCode, StartQr,
# and the settings page: SettingsSchema (against linux/lpsbasic/settings-schema.json), SettingsApi, SettingsHttp, SettingsCopy (no Android classes, no Gradle;
# the FTP checks use the loopback address 127.0.0.1 only). Needs the Kotlin 2.3.10
# compiler artifacts already present in the Gradle cache (they are after one successful Gradle build).
# Uses JAVA_HOME (JDK 17) and GRADLE_USER_HOME (default: %USERPROFILE%\.gradle), or the parameters below.
param(
    [string]$JavaHome = $env:JAVA_HOME,
    [string]$GradleUserHome = $(if ($env:GRADLE_USER_HOME) { $env:GRADLE_USER_HOME } else { Join-Path $env:USERPROFILE '.gradle' })
)
$ErrorActionPreference = 'Stop'
if (!$JavaHome) { throw 'Set JAVA_HOME to a JDK 17 or pass -JavaHome.' }
$java = Join-Path $JavaHome 'bin\java.exe'
$cache = Join-Path $GradleUserHome 'caches\modules-2\files-2.1'
function CachedJar($group, $name, $version) {
    $jar = Get-ChildItem "$cache\$group\$name\$version" -Recurse -File -Filter "$name-$version.jar" |
        Select-Object -First 1 -ExpandProperty FullName
    if (!$jar) { throw "Required artifact is not cached: $name $version" }
    $jar
}
$stdlib = CachedJar 'org.jetbrains.kotlin' 'kotlin-stdlib' '2.3.10'
$compiler = @(
    (CachedJar 'org.jetbrains.kotlin' 'kotlin-compiler-embeddable' '2.3.10')
    $stdlib
    (CachedJar 'org.jetbrains.kotlin' 'kotlin-script-runtime' '2.3.10')
    (CachedJar 'org.jetbrains.kotlin' 'kotlin-reflect' '1.6.10')
    (CachedJar 'org.jetbrains.kotlin' 'kotlin-daemon-embeddable' '2.3.10')
    (CachedJar 'org.jetbrains.kotlinx' 'kotlinx-coroutines-core-jvm' '1.8.0')
    (CachedJar 'org.jetbrains' 'annotations' '13.0')
) -join ';'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path ([System.IO.Path]::GetTempPath()) ("lps-android-host-" + [guid]::NewGuid())
New-Item -Path $out -ItemType Directory | Out-Null
try {
    $ErrorActionPreference = 'Continue' # compiler warnings go to stderr; failures are detected by exit code
    $main = "$root\app\src\main\kotlin\local\lpsbasic\poc"
    $test = "$root\app\src\test\kotlin\local\lpsbasic\poc\LogicChecks.kt"
    & $java -cp $compiler org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -no-stdlib -no-reflect -jvm-target 17 `
        -classpath $stdlib -d $out "$main\Config.kt" "$main\ImageValidation.kt" "$main\Watcher.kt" `
        "$main\FolderSource.kt" "$main\FtpServer.kt" "$main\FtpClient.kt" "$main\RemoteSource.kt" "$main\PhotoCleaner.kt" "$main\StartMotion.kt" "$main\QrCode.kt" "$main\StartQr.kt" "$main\StartLayout.kt" "$main\Battery.kt" `
        "$main\Json.kt" "$main\SettingsSchema.kt" "$main\SettingsApi.kt" "$main\SettingsHttp.kt" "$main\Discovery.kt" "$main\SettingsCopy.kt" "$main\WebViewCheck.kt" $test
    if ($LASTEXITCODE -ne 0) { throw 'Host checks compilation failed' }
    & $java -cp "$out;$stdlib" local.lpsbasic.poc.LogicChecksKt "$root\linux\lpsbasic\settings-schema.json"
    if ($LASTEXITCODE -ne 0) { throw 'Host checks failed' }
} finally {
    Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
}
