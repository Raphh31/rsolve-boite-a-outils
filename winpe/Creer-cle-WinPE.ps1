<#
  Rsolve : création de la clé USB WinPE avec la Boîte à outils
  ------------------------------------------------------------
  Prérequis (une seule fois, sur ton PC) :
    1. Windows ADK  : https://learn.microsoft.com/windows-hardware/get-started/adk-install
       (cocher au minimum « Deployment Tools »)
    2. Le module complémentaire « Windows PE add-on for the ADK » (même page)

  Utilisation (PowerShell en administrateur) :
    .\Creer-cle-WinPE.ps1                          -> crée un fichier ISO (à mettre sur une clé Ventoy, ou à graver)
    .\Creer-cle-WinPE.ps1 -Cle E                   -> écrit directement sur la clé E: (elle sera FORMATÉE)
    .\Creer-cle-WinPE.ps1 -Pilotes D:\Pilotes      -> ajoute des pilotes (stockage NVMe/RAID/Intel VMD, réseau…)
    .\Creer-cle-WinPE.ps1 -Exe D:\RsolveBoiteAOutils.exe  -> utilise cet exe au lieu de le télécharger
  La Boîte à outils (module Clé WinPE) lance ce script toute seule : pas besoin de le faire à la main.

  Sur une clé de 8 Go ou plus, deux partitions sont créées : une petite pour démarrer (FAT32, obligatoire pour l'UEFI)
  et le reste pour toi (exFAT) : fiches clients, rapports, sauvegardes, images de plus de 4 Go.

  Le script : copie WinPE, ajoute les composants utiles (WMI, .NET, PowerShell, stockage, BitLocker),
  passe tout en français (langue, clavier AZERTY, fuseau horaire), ajoute la Boîte à outils qui se lance
  au démarrage, puis fabrique la clé ou l'ISO.
#>
[CmdletBinding()]
param(
    [string]$Cle,
    [string]$Pilotes,
    [string]$Exe,
    [string]$Dossier = "C:\RsolveWinPE",
    [string]$Iso = "$env:USERPROFILE\Desktop\Rsolve-WinPE.iso",
    # Confirmation déjà donnée (par la Boîte à outils) : ne pas redemander
    [switch]$Oui,
    # Réservé aux tests automatiques : accepte un disque virtuel à la place d'une clé
    [switch]$DisqueVirtuel
)

$ErrorActionPreference = 'Stop'

function Info($t)  { Write-Host "==> $t" -ForegroundColor Cyan }
function Ok($t)    { Write-Host "    $t" -ForegroundColor Green }
function Stop-Avec($t) { Write-Host "ERREUR : $t" -ForegroundColor Red; exit 1 }

# Lance dism et vérifie son résultat : une étape ratée en silence donnerait une clé qui ne marche pas, découverte chez le client
function Dism-Ok([string]$quoi, [string[]]$arguments, [switch]$Facultatif) {
    # PowerShell 5.1 transforme la moindre ligne d'erreur d'un outil en exception : on regarde le code de sortie à la place
    $ErrorActionPreference = 'Continue'
    $sortie = & dism.exe @arguments 2>&1
    if ($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq 3010) { return }
    $detail = ($sortie | Where-Object { "$_".Trim() } | Select-Object -Last 4) -join ' '
    if ($Facultatif) { Write-Host "    (ignoré : $quoi, code $LASTEXITCODE)" -ForegroundColor DarkYellow; return }
    throw "$quoi (dism, code $LASTEXITCODE) : $detail"
}

function Lancer-Cmd([string]$quoi, [string]$ligne) {
    # La ligne passe par une variable : donnée en argument, PowerShell 5.1 y ajoute des guillemets et cmd ne la comprend plus
    $ErrorActionPreference = 'Continue'
    $env:RSOLVE_LIGNE = $ligne
    $sortie = cmd.exe /d /c '%RSOLVE_LIGNE%' 2>&1
    if ($LASTEXITCODE -ne 0) {
        $detail = ($sortie | Where-Object { "$_".Trim() } | Select-Object -Last 4) -join ' '
        throw "$quoi (code $LASTEXITCODE) : $detail"
    }
}

# --- Droits administrateur ---
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Stop-Avec "lance PowerShell en administrateur (clic droit > Exécuter en tant qu'administrateur)."
}

# --- ADK ---
$adk = "${env:ProgramFiles(x86)}\Windows Kits\10\Assessment and Deployment Kit"
$env1 = Join-Path $adk "Deployment Tools\DandISetEnv.bat"
$ocs  = Join-Path $adk "Windows Preinstallation Environment\amd64\WinPE_OCs"
if (-not (Test-Path $env1)) { Stop-Avec "Windows ADK introuvable. Installe-le : https://learn.microsoft.com/windows-hardware/get-started/adk-install" }
if (-not (Test-Path $ocs))  { Stop-Avec "Le module « Windows PE add-on » de l'ADK n'est pas installé (même page)." }

# --- Exe de la boîte à outils ---
if (-not $Exe) {
    $local = Join-Path $PSScriptRoot "RsolveBoiteAOutils.exe"
    if (Test-Path $local) { $Exe = $local }
    else {
        Info "Téléchargement de la dernière version de la Boîte à outils"
        # Dossier temporaire neuf (nom imprévisible) : le fichier ne peut pas être remplacé en douce
        $tmp = Join-Path $env:TEMP ("rsolve-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $tmp | Out-Null
        $Exe = Join-Path $tmp "RsolveBoiteAOutils.exe"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        try {
            $rel = Invoke-RestMethod "https://api.github.com/repos/Raphh31/rsolve-boite-a-outils/releases/latest" -Headers @{ 'User-Agent' = 'Rsolve' }
            $asset = $rel.assets | Where-Object name -eq 'RsolveBoiteAOutils.exe'
            $url = $asset.browser_download_url
            if ($url -notlike 'https://github.com/Raphh31/rsolve-boite-a-outils/releases/download/*') { throw "adresse inattendue : $url" }
            Invoke-WebRequest $url -OutFile $Exe -UseBasicParsing
            # Empreinte publiée avec la release : le fichier doit être identique, octet pour octet
            $hashAsset = $rel.assets | Where-Object name -eq 'RsolveBoiteAOutils.exe.sha256'
            if ($hashAsset) {
                $c = (Invoke-WebRequest $hashAsset.browser_download_url -UseBasicParsing).Content
                if ($c -is [byte[]]) { $c = [Text.Encoding]::ASCII.GetString($c) }
                $expected = ($c.Trim() -split '\s+')[0]
                $actual = (Get-FileHash $Exe -Algorithm SHA256).Hash
                if ($expected -ne $actual) { throw "empreinte SHA-256 différente de celle publiée" }
                Ok "Empreinte SHA-256 vérifiée"
            }
            $name = [Reflection.AssemblyName]::GetAssemblyName($Exe).Name
            if ($name -ne 'RsolveBoiteAOutils') { throw "le fichier téléchargé n'est pas la Boîte à outils" }
        } catch {
            Stop-Avec "téléchargement impossible ou fichier refusé ($($_.Exception.Message)). Télécharge l'exe à la main et relance avec -Exe chemin\RsolveBoiteAOutils.exe"
        }
    }
}
if (-not (Test-Path $Exe)) { Stop-Avec "exe introuvable : $Exe" }
Ok "Boîte à outils : $Exe"

# --- Copie de travail WinPE ---
if (Test-Path "$Dossier\mount\Windows") {
    Info "Démontage d'une ancienne image restée montée"
    & dism /Unmount-Image /MountDir:"$Dossier\mount" /Discard | Out-Null
}
# Sécurité : on ne supprime le dossier de travail que s'il a été créé par ce script (fichier témoin) ou s'il est vide
$Dossier = [IO.Path]::GetFullPath($Dossier).TrimEnd('\')
if ($Dossier.Length -le 3) { Stop-Avec "-Dossier ne peut pas être la racine d'un disque." }
$temoin = Join-Path $Dossier "rsolve-winpe.txt"
if (Test-Path $Dossier) {
    $vide = -not (Get-ChildItem -LiteralPath $Dossier -Force | Select-Object -First 1)
    if ((Test-Path $temoin) -or $vide) { Remove-Item -LiteralPath $Dossier -Recurse -Force }
    else { Stop-Avec "le dossier $Dossier existe déjà et n'a pas été créé par ce script : choisis-en un autre avec -Dossier." }
}
Info "Copie des fichiers WinPE (copype)"
try { Lancer-Cmd "copype a échoué" "call `"$env1`" >nul & copype amd64 `"$Dossier`"" } catch { Stop-Avec $_.Exception.Message }
if (-not (Test-Path "$Dossier\media\sources\boot.wim")) { Stop-Avec "copype n'a pas créé boot.wim." }
Set-Content -LiteralPath $temoin -Value "Dossier de travail de Creer-cle-WinPE.ps1 (Rsolve). Peut être supprimé." -Encoding UTF8

$mount = "$Dossier\mount"
$monte = $false
try {
Info "Montage de l'image"
Dism-Ok "montage de l'image" @('/Mount-Image', "/ImageFile:$Dossier\media\sources\boot.wim", '/Index:1', "/MountDir:$mount")
$monte = $true

# --- Composants (l'ordre compte : WMI avant NetFx, NetFx avant PowerShell…) ---
$composants = @(
    'WinPE-WMI', 'WinPE-NetFx', 'WinPE-Scripting', 'WinPE-PowerShell',
    'WinPE-StorageWMI', 'WinPE-DismCmdlets', 'WinPE-EnhancedStorage', 'WinPE-SecureStartup', 'WinPE-FMAPI'
)
Info "Ajout du français"
$lp = Join-Path $ocs "fr-fr\lp.cab"
if (Test-Path $lp) { Dism-Ok "langue française" @("/Image:$mount", '/Add-Package', "/PackagePath:$lp"); Ok "Langue française" }
foreach ($c in $composants) {
    $cab = Join-Path $ocs "$c.cab"
    if (-not (Test-Path $cab)) { Write-Host "    (absent : $c)" -ForegroundColor DarkYellow; continue }
    Info "Composant $c"
    Dism-Ok "composant $c" @("/Image:$mount", '/Add-Package', "/PackagePath:$cab")
    foreach ($lang in 'fr-fr', 'en-us') {
        $lcab = Join-Path $ocs "$lang\$($c)_$lang.cab"
        if (Test-Path $lcab) { Dism-Ok "langue de $c" @("/Image:$mount", '/Add-Package', "/PackagePath:$lcab") -Facultatif; break }
    }
}

# Espace de travail en mémoire : 32 Mo par défaut, trop peu pour DISM (capture / restauration d'image)
Info "Espace de travail WinPE : 512 Mo"
Dism-Ok "espace de travail" @("/Image:$mount", '/Set-ScratchSpace:512')

Info "Polices"
# L'image de Microsoft n'a pas toutes les variantes de Segoe UI : sans la normale, tous les textes s'affichent en italique
$polices = @{ 'Segoe UI (TrueType)' = 'segoeui.ttf'; 'Segoe UI Bold (TrueType)' = 'segoeuib.ttf'; 'Segoe UI Semibold (TrueType)' = 'seguisb.ttf'; 'Consolas (TrueType)' = 'consola.ttf' }
& reg.exe load HKLM\RSOLVE_WINPE "$mount\Windows\System32\config\SOFTWARE" | Out-Null
if ($LASTEXITCODE -eq 0) {
    foreach ($p in $polices.GetEnumerator()) {
        $ici = "$env:SystemRoot\Fonts\$($p.Value)"; $la = "$mount\Windows\Fonts\$($p.Value)"
        if (-not (Test-Path $la) -and (Test-Path $ici)) { Copy-Item $ici $la; Ok "Ajoutée : $($p.Value)" }
        if (Test-Path $la) { & reg.exe add "HKLM\RSOLVE_WINPE\Microsoft\Windows NT\CurrentVersion\Fonts" /v $p.Key /t REG_SZ /d $p.Value /f | Out-Null }
    }
    for ($i = 0; $i -lt 10; $i++) { & reg.exe unload HKLM\RSOLVE_WINPE | Out-Null; if ($LASTEXITCODE -eq 0) { break }; Start-Sleep 1 }
    if ($LASTEXITCODE -ne 0) { throw "registre de l'image impossible à refermer" }
}

Info "Langue, clavier AZERTY et fuseau horaire"
Dism-Ok "langue" @("/Image:$mount", '/Set-AllIntl:fr-FR') -Facultatif
Dism-Ok "clavier" @("/Image:$mount", '/Set-InputLocale:040c:0000040c') -Facultatif
Dism-Ok "fuseau horaire" @("/Image:$mount", '/Set-TimeZone:Romance Standard Time') -Facultatif

if ($Pilotes) {
    if (Test-Path $Pilotes) {
        Info "Ajout des pilotes de $Pilotes"
        Dism-Ok "certains pilotes" @("/Image:$mount", '/Add-Driver', "/Driver:$Pilotes", '/Recurse') -Facultatif
    } else { Write-Host "    Dossier de pilotes introuvable : $Pilotes" -ForegroundColor DarkYellow }
}

Info "Ajout de la Boîte à outils"
New-Item -ItemType Directory -Force -Path "$mount\Rsolve" | Out-Null
Copy-Item $Exe "$mount\Rsolve\RsolveBoiteAOutils.exe" -Force
@"
@echo off
wpeinit
rem Performances maximales
powercfg /s 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c
wpeutil SetKeyboardLayout 040c:0000040c
title Rsolve WinPE
echo.
echo   Rsolve WinPE : la Boite a outils se lance...
echo   (fermer la Boite a outils ne redemarre pas : tape "wpeutil reboot" pour redemarrer)
echo.
rem La version rangee sur la cle passe avant celle de l'image : elle se met a jour depuis Windows, sans refaire la cle
set APP=X:\Rsolve\RsolveBoiteAOutils.exe
for %%d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do if exist %%d:\rsolve-cle.txt if exist %%d:\Rsolve\RsolveBoiteAOutils.exe set APP=%%d:\Rsolve\RsolveBoiteAOutils.exe
start "" "%APP%"
"@ | Set-Content -Encoding ASCII "$mount\Windows\System32\startnet.cmd"

Info "Enregistrement de l'image"
Dism-Ok "enregistrement de l'image" @('/Unmount-Image', "/MountDir:$mount", '/Commit')
$monte = $false
} catch {
    $message = $_.Exception.Message
    # Une image laissée montée bloquerait le prochain essai
    if ($monte) { & dism.exe /Unmount-Image /MountDir:"$mount" /Discard 2>&1 | Out-Null }
    Stop-Avec $message
}

# Fichiers de démarrage signés avec le certificat 2023 de Microsoft si l'ADK sait le faire : ceux de 2011 expirent en 2026
# et des PC récents les refuseront. (Un très vieux PC jamais mis à jour peut au contraire refuser la nouvelle signature.)
$bootex = ''
$mk = Join-Path $adk "Windows Preinstallation Environment\MakeWinPEMedia.cmd"
if ((Test-Path $mk) -and (Select-String -LiteralPath $mk -Pattern 'bootex' -SimpleMatch -Quiet)) { $bootex = ' /bootex'; Ok "Démarrage signé avec le certificat 2023" }

if ($Cle) {
    $Cle = $Cle.TrimEnd(':', '\')
    if ($Cle -notmatch '^[A-Za-z]$') { Stop-Avec "-Cle attend une lettre de lecteur (ex. -Cle E)." }
    $vol = Get-Volume -DriveLetter $Cle -ErrorAction SilentlyContinue
    if (-not $vol) { Stop-Avec "lecteur $($Cle): introuvable." }
    # Sécurité : uniquement une clé ou un disque USB, jamais le disque de Windows
    $disk = Get-Partition -DriveLetter $Cle | Get-Disk
    if ($disk.IsBoot -or $disk.IsSystem) { Stop-Avec "$($Cle): est sur le disque de Windows : refusé." }
    $permis = $disk.BusType -eq 'USB' -or $vol.DriveType -eq 'Removable' -or ($DisqueVirtuel -and $disk.BusType -eq 'File Backed Virtual')
    if (-not $permis) { Stop-Avec "$($Cle): n'est pas une clé ni un disque USB ($($disk.BusType)) : refusé par sécurité." }
    if ($disk.Size -gt 600GB) { Stop-Avec "$($Cle): fait $([math]::Round($disk.Size/1GB)) Go : ça ressemble à un disque de sauvegarde, pas à une clé. Refusé par sécurité." }
    Write-Host "Disque : $($disk.FriendlyName), $([math]::Round($disk.Size/1GB,1)) Go" -ForegroundColor Yellow
    if (-not $Oui) {
        Write-Host ""
        Write-Host "La clé $($Cle): ($($vol.FileSystemLabel), $([math]::Round($vol.Size/1GB,1)) Go) va être ENTIÈREMENT EFFACÉE, toutes ses partitions comprises." -ForegroundColor Yellow
        $ok = Read-Host "Tape OUI pour continuer"
        if ($ok -ne 'OUI') { Stop-Avec "annulé. L'image est prête dans $Dossier" }
    }
    try {
        Info "Préparation de la clé"
        $deux = $disk.Size -ge 7GB
        $libre = [char[]](83..90 + 70..82) | Where-Object { -not (Test-Path "$($_):\") -and "$_" -ne $Cle } | Select-Object -First 1
        $lignes = @("select disk $($disk.Number)", 'clean', 'convert mbr noerr')
        if ($deux) {
            $lignes += 'create partition primary size=3072', 'format quick fs=fat32 label=WINPE', 'active', "assign letter=$Cle",
                       'create partition primary', 'format quick fs=exfat label=RSOLVE', "assign letter=$libre"
        } else {
            $lignes += 'create partition primary', 'format quick fs=fat32 label=WINPE', 'active', "assign letter=$Cle"
        }
        $script = Join-Path $Dossier 'cle.txt'
        Set-Content -LiteralPath $script -Value $lignes -Encoding ASCII
        $sortie = & diskpart.exe /s $script
        if ($LASTEXITCODE -ne 0) { throw "préparation de la clé (diskpart, code $LASTEXITCODE) : $(($sortie | Select-Object -Last 3) -join ' ')" }
        for ($i = 0; $i -lt 20 -and -not (Test-Path "$($Cle):\"); $i++) { Start-Sleep -Milliseconds 500 }

        Info "Écriture sur la clé $($Cle):"
        Lancer-Cmd "écriture de la clé" "call `"$env1`" >nul & MakeWinPEMedia /UFD /F `"$Dossier`" $($Cle):$bootex"
        if (-not (Test-Path "$($Cle):\sources\boot.wim") -or -not (Test-Path "$($Cle):\EFI\Boot\bootx64.efi")) { throw "il manque des fichiers de démarrage sur la clé" }

        # La Boîte à outils range fiches, rapports et réglages à côté de son exe : le même endroit sous Windows et dans WinPE
        $donnees = if ($deux) { "$($libre):" } else { "$($Cle):" }
        Set-Content -LiteralPath "$donnees\rsolve-cle.txt" -Encoding UTF8 -Value "Clé Rsolve. Ce fichier dit à la Boîte à outils, dans WinPE, de ranger ici les fiches clients et les rapports. Ne pas supprimer."
        New-Item -ItemType Directory -Force -Path "$donnees\Rsolve" | Out-Null
        Copy-Item $Exe "$donnees\Rsolve\RsolveBoiteAOutils.exe" -Force
    } catch { Stop-Avec $_.Exception.Message }
    if ($deux) { Ok "$($Cle): démarre le PC, $donnees garde tes fichiers et la Boîte à outils (dossier Rsolve)." }
    Ok "Clé prête. Démarre le PC dessus (touche F8, F11, F12 ou Échap selon la marque)."
} else {
    Info "Création de l'ISO"
    try {
        if (Test-Path $Iso) { Remove-Item $Iso -Force }
        Lancer-Cmd "création de l'ISO" "call `"$env1`" >nul & MakeWinPEMedia /ISO `"$Dossier`" `"$Iso`"$bootex"
        if (-not (Test-Path $Iso)) { throw "le fichier ISO n'a pas été créé" }
    } catch { Stop-Avec $_.Exception.Message }
    Ok "ISO prête : $Iso ($([math]::Round((Get-Item $Iso).Length/1MB)) Mo)"
    Ok "Astuce : copie-la sur une clé Ventoy pour l'avoir à côté de tes ISO Windows."
}
exit 0
