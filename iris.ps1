# Outil du projet Iris. Tout reste dans ce dossier (kit .NET et dépendances dans .outils).
#   .\iris.ps1 verifier   vérifie les calculs de la frise
#   .\iris.ps1 compiler   construit Iris
#   .\iris.ps1 lancer     construit puis ouvre Iris
#   .\iris.ps1 sauver     copie le projet (historique git compris) dans le dossier écrit dans .outils\sauvegarde.txt, sans rien y effacer
#   .\iris.ps1 paquet     fabrique le paquet .msix signé dans le dossier Paquet
#   .\iris.ps1 installer  installe Iris sur ce PC (la 1re fois, Windows demande d'accepter le certificat d'Iris)
#   .\iris.ps1 famille    prépare Paquet\Iris pour la famille.zip (paquet + certificat + Installer.cmd) à donner à un proche
#   .\iris.ps1 zip        fabrique Paquet\Iris-X.Y.Z-windows-x64.zip : à décompresser puis lancer Iris.exe, rien à installer
param([ValidateSet('verifier', 'compiler', 'lancer', 'sauver', 'paquet', 'installer', 'famille', 'zip')][string]$action = 'lancer')
$root = $PSScriptRoot
$env:DOTNET_CLI_HOME = "$root\.outils\home"
$env:NUGET_PACKAGES = "$root\.outils\nuget"
$env:NUGET_HTTP_CACHE_PATH = "$root\.outils\nuget-http"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$dotnet = "$root\.outils\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    & "$root\.outils\dotnet-install.ps1" -Channel 10.0 -InstallDir "$root\.outils\dotnet" -NoPath
}

switch ($action) {
    'verifier' { & $dotnet run --project "$root\Iris.Verif" }
    'paquet' {
        # Certificat personnel d'Iris (dans le magasin de l'utilisateur, clé non exportable) ; créé une seule fois.
        $subject = 'CN=kiks-lab (Iris)'
        $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object Subject -eq $subject | Select-Object -First 1
        if (-not $cert) {
            $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\CurrentUser\My `
                -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(10) -TextExtension @('2.5.29.19={text}')
        }
        New-Item -ItemType Directory -Force "$root\Paquet" | Out-Null
        Export-Certificate -Cert $cert -FilePath "$root\Paquet\Iris.cer" | Out-Null
        & $dotnet build "$root\Iris\Iris.csproj" -c Release -p:Platform=x64 -p:Paquet=true "-p:Empreinte=$($cert.Thumbprint)" -v:minimal
    }
    'installer' {
        $msix = Get-ChildItem "$root\Paquet" -Recurse -Filter Iris_*.msix | Sort-Object LastWriteTime | Select-Object -Last 1
        if (-not $msix) { Write-Host "Pas de paquet : lance d'abord .\iris.ps1 paquet"; exit 1 }
        $trusted = Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Subject -eq 'CN=kiks-lab (Iris)'
        if (-not $trusted) {
            # Une seule fois : Windows doit faire confiance au certificat d'Iris (fenêtre administrateur à accepter).
            Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -Command Import-Certificate -FilePath '$root\Paquet\Iris.cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
        }
        Add-AppxPackage -Path $msix.FullName -ForceApplicationShutdown
        Write-Host "Iris est installée : cherche « Iris » dans le menu Démarrer."
    }
    'famille' {
        $msix = Get-ChildItem "$root\Paquet" -Recurse -Filter Iris_*.msix | Sort-Object LastWriteTime | Select-Object -Last 1
        if (-not $msix) { Write-Host "Pas de paquet : lance d'abord .\iris.ps1 paquet"; exit 1 }
        $kit = "$root\Paquet\Iris pour la famille"
        New-Item -ItemType Directory -Force $kit | Out-Null
        Copy-Item $msix.FullName "$kit\Iris.msix" -Force
        Copy-Item "$root\Paquet\Iris.cer" "$kit\Iris.cer" -Force
        # Double-clic : Windows demande une fois l'accord administrateur (certificat), puis installe Iris.
        $cmd = @'
@echo off
echo Installation d'Iris...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile -Command Import-Certificate -FilePath ''%~dp0Iris.cer'' -CertStoreLocation Cert:\LocalMachine\TrustedPeople'; Add-AppxPackage -Path '%~dp0Iris.msix' -ForceApplicationShutdown"
echo.
echo Iris est installee : cherche Iris dans le menu Demarrer, puis connecte-toi avec ton compte Immich.
pause
'@
        Set-Content "$kit\Installer.cmd" $cmd -Encoding ascii
        $lisez = @'
Iris : l'application Windows pour les photos Immich.
1. Double-clique sur Installer.cmd et accepte la fenetre Windows (une seule fois).
2. Ouvre Iris depuis le menu Demarrer.
3. Connecte-toi avec l'adresse du serveur, ton e-mail et ton mot de passe Immich.
'@
        Set-Content "$kit\LISEZMOI.txt" $lisez -Encoding utf8
        Compress-Archive -Path "$kit\*" -DestinationPath "$root\Paquet\Iris pour la famille.zip" -Force
        Write-Host "Prêt : $root\Paquet\Iris pour la famille.zip"
    }
    'zip' {
        # Version à emporter : .NET et le Windows App SDK sont dans le dossier. « publish » oublie les écrans (.xbf, .pri) : on construit.
        $version = ([xml](Get-Content "$root\Iris\Iris.csproj" -Raw)).SelectSingleNode('//Version').InnerText
        $travail = "$root\Paquet\zip"
        if (Test-Path $travail) { Remove-Item $travail -Recurse -Force }
        & $dotnet build "$root\Iris\Iris.csproj" -c Release -p:Platform=x64 -p:SelfContained=true -p:DebugType=none "-p:PathMap=$root=Iris" -o "$travail\Iris" -v:minimal
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        foreach ($f in 'Iris.pri', 'App.xbf', 'coreclr.dll') { if (-not (Test-Path "$travail\Iris\$f")) { Write-Host "Incomplet : il manque $f"; exit 1 } }
        Remove-Item "$travail\Iris\*.appxrecipe", "$travail\Iris\*.pdb" -ErrorAction SilentlyContinue
        Copy-Item "$root\LICENSE" "$travail\Iris\LICENSE.txt"
        $lisez = @'
IRIS, unofficial Windows app for Immich / appli Windows non officielle pour Immich
https://github.com/kiks-lab/iris-for-immich

ENGLISH (Iris follows the language of Windows; to change it: Settings > Iris > Language)
1. Extract the whole folder first. Do not start Iris.exe from inside the zip.
2. Open Iris.exe. Windows may warn you because the app is not signed: More info > Run anyway.
3. Enter your Immich server address, e-mail and password.
Update: close Iris and replace this folder. Settings are kept.
Remove: delete this folder, and %LOCALAPPDATA%\Iris for settings and cache.

FRANÇAIS (Iris suit la langue de Windows ; pour en changer : Paramètres > Iris > Language / Langue)
1. Extrais d'abord tout le dossier. Ne lance pas Iris.exe depuis le zip.
2. Ouvre Iris.exe. Windows peut afficher un avertissement, car l'appli n'est pas signée : Informations complémentaires > Exécuter quand même.
3. Entre l'adresse de ton serveur Immich, ton e-mail et ton mot de passe.
Mise à jour : ferme Iris et remplace ce dossier. Les réglages restent.
Suppression : efface ce dossier, et %LOCALAPPDATA%\Iris pour les réglages et le cache.
'@
        Set-Content "$travail\Iris\LISEZMOI - README.txt" $lisez -Encoding utf8
        $zip = "$root\Paquet\Iris-$version-windows-x64.zip"
        if (Test-Path $zip) { Remove-Item $zip -Force }
        & "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C $travail Iris
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Write-Host "Prêt : $zip"
        Write-Host "SHA-256 : $((Get-FileHash $zip -Algorithm SHA256).Hash.ToLower())"
    }
    'sauver' {
        $x = 'dotnet', 'nuget', 'nuget-http', 'home' | ForEach-Object { "$root\.outils\$_" }
        $vers = Get-Content "$root\.outils\sauvegarde.txt" -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $vers) { Write-Host "Écris d'abord le dossier de sauvegarde dans .outils\sauvegarde.txt"; exit 1 }
        robocopy $root $vers.Trim() /E /NP /NFL /NDL /XD bin obj @x | Select-Object -Last 8
        if ($LASTEXITCODE -lt 8) { $global:LASTEXITCODE = 0 } # robocopy : moins de 8 = réussi
    }
    default {
        & $dotnet build "$root\Iris\Iris.csproj" -c Debug -p:Platform=x64 -v:minimal
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        if ($action -eq 'lancer') {
            $exe = Get-ChildItem "$root\Iris\bin" -Recurse -Filter Iris.exe | Sort-Object LastWriteTime | Select-Object -Last 1
            Start-Process $exe.FullName
        }
    }
}
exit $LASTEXITCODE
