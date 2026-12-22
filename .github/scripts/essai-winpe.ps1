<#
Fait démarrer la clé WinPE fabriquée par la CI dans une machine virtuelle Hyper-V (UEFI), avec un faux PC client.
1. Démarrage normal : photos de l'écran, comme si on avait la clé dans la main.
2. Démarrage d'essai : l'appli lance son auto-test et photographie ses écrans DANS WinPE, puis éteint la machine.
Résultats : dossiers captures-vm et captures-winpe dans RUNNER_TEMP, et l'auto-test dans le journal.
Windows PowerShell 5.1 (accès WMI à l'écran et au clavier de la machine virtuelle).
#>
param([Parameter(Mandatory)][string]$Vhd)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$tmp = $env:RUNNER_TEMP
$photos = Join-Path $tmp 'captures-vm'
New-Item -ItemType Directory -Force $photos | Out-Null

function Dp([string[]]$lignes) {
    $f = Join-Path $tmp 'dp.txt'; Set-Content $f $lignes -Encoding ascii
    $s = diskpart.exe /s $f; if ($LASTEXITCODE -ne 0) { Write-Host ($s -join "`n"); throw "diskpart : code $LASTEXITCODE" }
}

# --- Faux PC client : disque GPT avec partition de démarrage et un « Windows » (registre et fichiers de la machine de test) ---
$pc = Join-Path $tmp 'client.vhdx'
Dp @("create vdisk file=`"$pc`" maximum=4096 type=expandable", "select vdisk file=`"$pc`"", 'attach vdisk', 'convert gpt',
    'create partition efi size=100', 'format quick fs=fat32 label=SYSTEM', 'create partition msr size=16',
    'create partition primary', 'format quick fs=ntfs label=Windows', 'assign letter=W')
New-Item -ItemType Directory -Force W:\Windows\System32\config, W:\Windows\System32\drivers, W:\Windows\SysWOW64, 'W:\Program Files', W:\Users\Client\Desktop, W:\Users\Client\Documents, W:\Users\Client\Pictures | Out-Null
foreach ($r in 'SYSTEM', 'SOFTWARE') { reg.exe save "HKLM\$r" "W:\Windows\System32\config\$r" /y | Out-Null }
Copy-Item C:\Windows\System32\ntoskrnl.exe, C:\Windows\System32\kernel32.dll W:\Windows\System32\
Copy-Item C:\Windows\explorer.exe W:\Windows\
Set-Content W:\Users\Client\Desktop\lettre.txt 'Bonjour' ; Set-Content W:\Users\Client\Documents\facture.txt '42'
Dp @("select vdisk file=`"$pc`"", 'detach vdisk')

function Detacher { Dp @("select vdisk file=`"$Vhd`"", 'detach vdisk') }
function Attacher { Dp @("select vdisk file=`"$Vhd`"", 'attach vdisk'); Start-Sleep 5 }
function Lettre($nom) { for ($i = 0; $i -lt 30; $i++) { $l = (Get-Volume | Where-Object FileSystemLabel -eq $nom | Select-Object -First 1).DriveLetter; if ($l) { return "$($l):" }; Start-Sleep 1 }; throw "volume $nom introuvable" }

# --- Machine virtuelle ---
$nom = 'essai-winpe'
Detacher
New-VM -Name $nom -MemoryStartupBytes 3GB -Generation 2 -NoVHD | Out-Null
Set-VM -Name $nom -ProcessorCount 2 -StaticMemory -CheckpointType Disabled -AutomaticStopAction TurnOff
Add-VMHardDiskDrive -VMName $nom -Path $Vhd
Add-VMHardDiskDrive -VMName $nom -Path $pc
Set-VMFirmware -VMName $nom -EnableSecureBoot Off -FirstBootDevice (Get-VMHardDiskDrive -VMName $nom | Where-Object Path -eq $Vhd)
$ns = 'root\virtualization\v2'
$machine = Get-WmiObject -Namespace $ns -Class Msvm_ComputerSystem -Filter "ElementName='$nom'"
$service = Get-WmiObject -Namespace $ns -Class Msvm_VirtualSystemManagementService

Add-Type -AssemblyName System.Drawing
$script:n = 0
function Photo([string]$quoi) {
    $script:n++
    $f = Join-Path $photos ('{0:00}_{1}.png' -f $script:n, $quoi)
    $reglages = $machine.GetRelated('Msvm_VirtualSystemSettingData') | Select-Object -First 1
    $l = 1024; $h = 768
    $r = $service.GetVirtualSystemThumbnailImage($reglages, $l, $h)
    if (-not $r.ImageData -or $r.ImageData.Count -lt $l * $h * 2) { return $null }
    $b = New-Object Drawing.Bitmap $l, $h, ([Drawing.Imaging.PixelFormat]::Format16bppRgb565)
    $d = $b.LockBits((New-Object Drawing.Rectangle 0, 0, $l, $h), 'WriteOnly', $b.PixelFormat)
    [Runtime.InteropServices.Marshal]::Copy([byte[]]$r.ImageData, 0, $d.Scan0, $l * $h * 2)
    $b.UnlockBits($d); $b.Save($f, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    return $f
}
# Part de l'écran à la couleur de fond de l'appli (#0A1A2B)
function PartRsolve([string]$f) {
    if (-not $f -or -not (Test-Path $f)) { return 0 }
    $b = New-Object Drawing.Bitmap $f
    try {
        $t = 0; $ok = 0
        for ($x = 5; $x -lt $b.Width; $x += 16) { for ($y = 5; $y -lt $b.Height; $y += 16) { $t++; $p = $b.GetPixel($x, $y); if ([Math]::Abs($p.R - 10) -lt 14 -and [Math]::Abs($p.G - 26) -lt 16 -and [Math]::Abs($p.B - 43) -lt 26) { $ok++ } } }
        return $ok / $t
    } finally { $b.Dispose() }
}
function Chercher([string]$mot) {
    # Le clavier n'existe que machine allumée
    $clavier = Get-WmiObject -Namespace $ns -Class Msvm_Keyboard -Filter "SystemName='$($machine.Name)'" | Select-Object -First 1
    if (-not $clavier) { Write-Host "Clavier de la machine virtuelle introuvable : recherche « $mot » pas essayée"; return }
    [void]$clavier.PressKey(0x11); [void]$clavier.TypeKey(0x4B); [void]$clavier.ReleaseKey(0x11); Start-Sleep 2
    # Codes de touches (clavier AZERTY dans WinPE), pas de texte : Hyper-V taperait comme sur un clavier américain
    foreach ($c in $mot.ToUpper().ToCharArray()) { [void]$clavier.TypeKey([int]$c); Start-Sleep -Milliseconds 80 }
    Start-Sleep 3; [void](Photo "recherche_$mot"); [void]$clavier.TypeKey(0x0D); Start-Sleep 20; [void](Photo "ecran_$mot")
}

# 1. Démarrage normal
Start-VM $nom
$debut = Get-Date; $vu = $false
while (((Get-Date) - $debut).TotalMinutes -lt 12) {
    Start-Sleep 20
    $part = PartRsolve (Photo 'demarrage')
    Write-Host ("{0:0.0} min : {1:P0} de l'écran aux couleurs de l'appli" -f ((Get-Date) - $debut).TotalMinutes, $part)
    if ($part -gt 0.25) { $vu = $true; break }
}
if ($vu) {
    Start-Sleep 45; [void](Photo 'bilan')
    foreach ($mot in 'partition', 'boot', 'sauvegarde', 'outils') { Chercher $mot }
}
Stop-VM $nom -TurnOff -Force; Start-Sleep 3

# 2. Démarrage d'essai : seul le script de lancement change
Attacher
$k = Lettre 'WINPE'
$m = Join-Path $tmp 'essai-mount'; New-Item -ItemType Directory -Force $m | Out-Null
Set-ItemProperty "$k\sources\boot.wim" -Name IsReadOnly -Value $false
dism.exe /Mount-Image "/ImageFile:$k\sources\boot.wim" /Index:1 "/MountDir:$m" | Select-Object -Last 1 | Write-Host
if ($LASTEXITCODE -ne 0) { throw 'montage de boot.wim' }
Write-Host ('Polices de l''image : ' + ((Get-ChildItem "$m\Windows\Fonts\*.ttf", "$m\Windows\Fonts\*.ttc" | ForEach-Object { "$($_.Name) $([int]($_.Length/1KB))" }) -join ', '))
@"
@echo off
wpeinit
for %%d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do if exist %%d:\rsolve-cle.txt set CLE=%%d:
start /wait "" X:\Rsolve\RsolveBoiteAOutils.exe --autotest %CLE%\autotest-winpe.txt
start /wait "" X:\Rsolve\RsolveBoiteAOutils.exe --captures %CLE%\captures-winpe
wpeutil shutdown
"@ | Set-Content "$m\Windows\System32\startnet.cmd" -Encoding ascii
dism.exe /Unmount-Image "/MountDir:$m" /Commit | Select-Object -Last 1 | Write-Host
if ($LASTEXITCODE -ne 0) { throw 'enregistrement de boot.wim' }
Detacher
Start-VM $nom
$debut = Get-Date; $derniere = 0
while (((Get-Date) - $debut).TotalMinutes -lt 20 -and (Get-VM $nom).State -ne 'Off') {
    Start-Sleep 10
    $s = [int]((Get-Date) - $debut).TotalSeconds
    if ($s - $derniere -ge 90) { $derniere = $s; try { [void](Photo 'essai') } catch { } }
}
$fini = (Get-VM $nom).State -eq 'Off'
Write-Host ("Essai dans WinPE : {0} en {1:0} min" -f $(if ($fini) { 'machine éteinte normalement' } else { 'PAS TERMINÉ' }), ((Get-Date) - $debut).TotalMinutes)
if (-not $fini) { Stop-VM $nom -TurnOff -Force }
Start-Sleep 5
Remove-VM $nom -Force

Attacher
$s = Lettre 'RSOLVE'
if (Test-Path "$s\captures-winpe") { Copy-Item "$s\captures-winpe" (Join-Path $tmp 'captures-winpe') -Recurse -Force }
if (Test-Path "$s\captures-winpe\fige.txt") { Get-Content "$s\captures-winpe\fige.txt" -Encoding UTF8 | Write-Host }
$echecs = 0
if (Test-Path "$s\autotest-winpe.txt") { $t = Get-Content "$s\autotest-winpe.txt" -Encoding UTF8; $t | Write-Host; $echecs = @($t | Where-Object { $_ -like 'ÉCHEC*' }).Count } else { Write-Host 'Pas de résultat d''auto-test dans WinPE.'; $echecs = 1 }
Detacher
if (-not $vu) { Write-Host '##[error]L''appli ne s''est pas affichée dans WinPE'; exit 1 }
if (-not $fini -or $echecs -gt 0 -or (Test-Path (Join-Path $tmp 'captures-winpe\fige.txt'))) { Write-Host '##[error]Essai dans WinPE raté'; exit 1 }
exit 0
