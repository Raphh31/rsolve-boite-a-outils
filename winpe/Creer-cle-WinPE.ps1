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
    [string]$Iso = "$env:USERPROFILE\Desktop\Rsolve-WinPE.iso"
)

$ErrorActionPreference = 'Stop'

function Info($t)  { Write-Host "==> $t" -ForegroundColor Cyan }
function Ok($t)    { Write-Host "    $t" -ForegroundColor Green }
function Stop-Avec($t) { Write-Host "ERREUR : $t" -ForegroundColor Red; exit 1 }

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
cmd /c "call `"$env1`" >nul && copype amd64 `"$Dossier`"" | Out-Null
if (-not (Test-Path "$Dossier\media\sources\boot.wim")) { Stop-Avec "copype a échoué." }
Set-Content -LiteralPath $temoin -Value "Dossier de travail de Creer-cle-WinPE.ps1 (Rsolve). Peut être supprimé." -Encoding UTF8

$mount = "$Dossier\mount"
Info "Montage de l'image"
& dism /Mount-Image /ImageFile:"$Dossier\media\sources\boot.wim" /Index:1 /MountDir:"$mount" | Out-Null

# --- Composants (l'ordre compte : WMI avant NetFx, NetFx avant PowerShell…) ---
$composants = @(
    'WinPE-WMI', 'WinPE-NetFx', 'WinPE-Scripting', 'WinPE-PowerShell',
    'WinPE-StorageWMI', 'WinPE-DismCmdlets', 'WinPE-EnhancedStorage', 'WinPE-SecureStartup', 'WinPE-FMAPI'
)
Info "Ajout du français"
$lp = Join-Path $ocs "fr-fr\lp.cab"
if (Test-Path $lp) { & dism /Image:"$mount" /Add-Package /PackagePath:"$lp" | Out-Null; Ok "Langue française" }
foreach ($c in $composants) {
    $cab = Join-Path $ocs "$c.cab"
    if (-not (Test-Path $cab)) { Write-Host "    (absent : $c)" -ForegroundColor DarkYellow; continue }
    Info "Composant $c"
    & dism /Image:"$mount" /Add-Package /PackagePath:"$cab" | Out-Null
    foreach ($lang in 'fr-fr', 'en-us') {
        $lcab = Join-Path $ocs "$lang\$($c)_$lang.cab"
        if (Test-Path $lcab) { & dism /Image:"$mount" /Add-Package /PackagePath:"$lcab" | Out-Null; break }
    }
}

# Espace de travail en mémoire : 32 Mo par défaut, trop peu pour DISM (capture / restauration d'image)
Info "Espace de travail WinPE : 512 Mo"
& dism /Image:"$mount" /Set-ScratchSpace:512 | Out-Null

Info "Langue, clavier AZERTY et fuseau horaire"
& dism /Image:"$mount" /Set-AllIntl:fr-FR | Out-Null
& dism /Image:"$mount" /Set-InputLocale:040c:0000040c | Out-Null
& dism /Image:"$mount" /Set-TimeZone:"Romance Standard Time" | Out-Null

if ($Pilotes) {
    if (Test-Path $Pilotes) {
        Info "Ajout des pilotes de $Pilotes"
        & dism /Image:"$mount" /Add-Driver /Driver:"$Pilotes" /Recurse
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
start "" X:\Rsolve\RsolveBoiteAOutils.exe
"@ | Set-Content -Encoding ASCII "$mount\Windows\System32\startnet.cmd"

Info "Enregistrement de l'image"
& dism /Unmount-Image /MountDir:"$mount" /Commit | Out-Null

if ($Cle) {
    $Cle = $Cle.TrimEnd(':', '\')
    if ($Cle -notmatch '^[A-Za-z]$') { Stop-Avec "-Cle attend une lettre de lecteur (ex. -Cle E)." }
    $vol = Get-Volume -DriveLetter $Cle -ErrorAction SilentlyContinue
    if (-not $vol) { Stop-Avec "lecteur $($Cle): introuvable." }
    # Sécurité : uniquement une clé ou un disque USB, jamais le disque de Windows
    $disk = Get-Partition -DriveLetter $Cle | Get-Disk
    if ($disk.IsBoot -or $disk.IsSystem) { Stop-Avec "$($Cle): est sur le disque de Windows : refusé." }
    if ($disk.BusType -ne 'USB' -and $vol.DriveType -ne 'Removable') { Stop-Avec "$($Cle): n'est pas une clé ni un disque USB ($($disk.BusType)) : refusé par sécurité." }
    Write-Host "Disque : $($disk.FriendlyName), $([math]::Round($disk.Size/1GB,1)) Go" -ForegroundColor Yellow
    Write-Host ""
    Write-Host "La clé $($Cle): ($($vol.FileSystemLabel), $([math]::Round($vol.Size/1GB,1)) Go) va être ENTIÈREMENT EFFACÉE." -ForegroundColor Yellow
    $ok = Read-Host "Tape OUI pour continuer"
    if ($ok -ne 'OUI') { Stop-Avec "annulé. L'image est prête dans $Dossier" }
    Info "Écriture sur la clé $($Cle):"
    cmd /c "call `"$env1`" >nul && MakeWinPEMedia /UFD /F `"$Dossier`" $($Cle):"
    Ok "Clé prête. Démarre le PC dessus (touche F8, F11, F12 ou Échap selon la marque)."
} else {
    Info "Création de l'ISO"
    if (Test-Path $Iso) { Remove-Item $Iso -Force }
    cmd /c "call `"$env1`" >nul && MakeWinPEMedia /ISO `"$Dossier`" `"$Iso`""
    Ok "ISO prête : $Iso"
    Ok "Astuce : copie-la sur une clé Ventoy pour l'avoir à côté de tes ISO Windows."
}
