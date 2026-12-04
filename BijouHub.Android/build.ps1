# Builds the signed APK into BijouHub.Android/dist. The signing key and its password live outside the
# repository, in %USERPROFILE%\BijouHub-signing. Every update must be signed with that same key.
$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    $signing = Join-Path $env:USERPROFILE "BijouHub-signing"
    $jdk = (Get-ChildItem "C:\Program Files\Microsoft" -Filter "jdk-21*" | Select-Object -Last 1).FullName
    $password = (Get-Content (Join-Path $signing "password.txt") -Raw).Trim()
    $env:BIJOUHUB_KEY_PASSWORD = $password
    dotnet publish BijouHub.Android.csproj -c Release -o dist --nologo -v q `
        "-p:AndroidSdkDirectory=$env:LOCALAPPDATA\Android\Sdk" "-p:JavaSdkDirectory=$jdk" `
        -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$signing\bijouhub.keystore" -p:AndroidSigningKeyAlias=bijouhub `
        "-p:AndroidSigningStorePass=env:BIJOUHUB_KEY_PASSWORD" "-p:AndroidSigningKeyPass=env:BIJOUHUB_KEY_PASSWORD" @args
    if ($LASTEXITCODE -ne 0) { throw "build failed" }
    Copy-Item dist\com.bijounga.bijouhub-Signed.apk dist\BijouHub.apk -Force
}
finally {
    Remove-Item Env:BIJOUHUB_KEY_PASSWORD -ErrorAction SilentlyContinue
    Pop-Location
}
