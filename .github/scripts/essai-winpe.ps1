<#
Fait démarrer la clé WinPE fabriquée par la CI dans une machine virtuelle (QEMU, démarrage UEFI), avec un faux PC client.
1. Démarrage normal : photos de l'écran, comme si on avait la clé dans la main.
2. Démarrage d'essai : l'appli lance son auto-test et photographie ses écrans DANS WinPE, puis éteint la machine.
Résultats : dossiers captures-vm et captures-winpe dans RUNNER_TEMP, et l'auto-test dans le journal.
#>
param([Parameter(Mandatory)][string]$Vhd)
$ErrorActionPreference = 'Stop'
$tmp = $env:RUNNER_TEMP
$photos = Join-Path $tmp 'captures-vm'
New-Item -ItemType Directory -Force $photos | Out-Null

function Diskpart([string[]]$lignes) {
    $f = Join-Path $tmp 'dp.txt'; Set-Content $f $lignes -Encoding ascii
    $s = diskpart /s $f; if ($LASTEXITCODE -ne 0) { Write-Host ($s -join "`n"); throw "diskpart : code $LASTEXITCODE" }
}

# --- QEMU ---
choco install qemu -y --no-progress | Select-Object -Last 3 | Write-Host
$qemu = 'C:\Program Files\qemu'
if (-not (Test-Path "$qemu\qemu-system-x86_64.exe")) { throw 'QEMU absent' }
& "$qemu\qemu-system-x86_64.exe" --version | Select-Object -First 1 | Write-Host

# --- Faux PC client : disque GPT avec partition de démarrage et un « Windows » (registre et fichiers de la machine de test) ---
$pc = Join-Path $tmp 'client.vhdx'
Diskpart @("create vdisk file=`"$pc`" maximum=4096 type=expandable", "select vdisk file=`"$pc`"", 'attach vdisk', 'convert gpt',
    'create partition efi size=100', 'format quick fs=fat32 label=SYSTEM', 'create partition msr size=16',
    'create partition primary', 'format quick fs=ntfs label=Windows', 'assign letter=W')
New-Item -ItemType Directory -Force W:\Windows\System32\config, W:\Windows\System32\drivers, W:\Windows\SysWOW64, 'W:\Program Files', W:\Users\Client\Desktop, W:\Users\Client\Documents, W:\Users\Client\Pictures | Out-Null
foreach ($r in 'SYSTEM', 'SOFTWARE') { reg save "HKLM\$r" "W:\Windows\System32\config\$r" /y | Out-Null }
Copy-Item C:\Windows\System32\ntoskrnl.exe, C:\Windows\System32\kernel32.dll W:\Windows\System32\
Copy-Item C:\Windows\explorer.exe W:\Windows\
Set-Content W:\Users\Client\Desktop\lettre.txt 'Bonjour' ; Set-Content W:\Users\Client\Documents\facture.txt '42'
Diskpart @("select vdisk file=`"$pc`"", 'detach vdisk')

function Detacher { Diskpart @("select vdisk file=`"$Vhd`"", 'detach vdisk') }
function Attacher { Diskpart @("select vdisk file=`"$Vhd`"", 'attach vdisk'); Start-Sleep 5 }
function Lettre($nom) { for ($i = 0; $i -lt 30; $i++) { $l = (Get-Volume | Where-Object FileSystemLabel -eq $nom | Select-Object -First 1).DriveLetter; if ($l) { return "$($l):" }; Start-Sleep 1 }; throw "volume $nom introuvable" }

# --- Machine virtuelle ---
$script:n = 0
function Commande([string]$texte) {
    $c = [Net.Sockets.TcpClient]::new('127.0.0.1', 4444)
    try { $s = $c.GetStream(); $w = [IO.StreamWriter]::new($s); $w.AutoFlush = $true; Start-Sleep -Milliseconds 200; foreach ($l in $texte -split "`n") { $w.WriteLine($l); Start-Sleep -Milliseconds 120 }; Start-Sleep -Milliseconds 700 }
    finally { $c.Dispose() }
}
function Photo([string]$nom) {
    $script:n++
    $f = Join-Path $photos ('{0:00}_{1}.png' -f $script:n, $nom)
    Commande ("screendump " + $f.Replace('\', '/') + " -f png")
    return $f
}
# Part de l'écran à la couleur de fond de l'appli (#0A1A2B)
Add-Type -AssemblyName System.Drawing
function PartRsolve([string]$f) {
    if (-not (Test-Path $f)) { return 0 }
    try { $b = [Drawing.Bitmap]::new($f) } catch { return 0 }
    try {
        $t = 0; $ok = 0
        for ($x = 5; $x -lt $b.Width; $x += 16) { for ($y = 5; $y -lt $b.Height; $y += 16) { $t++; $p = $b.GetPixel($x, $y); if ([Math]::Abs($p.R - 10) -lt 14 -and [Math]::Abs($p.G - 26) -lt 16 -and [Math]::Abs($p.B - 43) -lt 26) { $ok++ } } }
        return $ok / $t
    } finally { $b.Dispose() }
}
function Demarrer {
    $a = @('-machine', 'q35', '-accel', 'whpx,kernel-irqchip=off', '-accel', 'tcg,thread=multi', '-cpu', 'max', '-smp', '4', '-m', '3072',
        '-drive', "`"if=pflash,format=raw,readonly=on,file=$qemu\share\edk2-x86_64-code.fd`"",
        '-device', 'qemu-xhci', '-drive', "if=none,id=cle,format=vhdx,file=$Vhd", '-device', 'usb-storage,drive=cle,bootindex=0,removable=on',
        '-drive', "if=none,id=pc,format=vhdx,file=$pc", '-device', 'ide-hd,drive=pc,serial=RSOLVE-ESSAI', '-nic', 'user,model=e1000e',
        '-smbios', 'type=1,manufacturer=Rsolve,product=PC-Essai,serial=ESSAI-0001',
        '-vga', 'std', '-display', 'none', '-monitor', 'tcp:127.0.0.1:4444,server,nowait')
    $p = Start-Process "$qemu\qemu-system-x86_64.exe" -ArgumentList $a -PassThru -RedirectStandardError "$tmp\qemu.err" -RedirectStandardOutput "$tmp\qemu.out"
    Start-Sleep 6
    Get-Content "$tmp\qemu.err" -ErrorAction SilentlyContinue | Select-Object -First 5 | Write-Host
    if ($p.HasExited) { throw "QEMU s'est arrêté tout de suite (code $($p.ExitCode))" }
    return $p
}
function Taper([string]$texte) { Commande ((($texte.ToCharArray() | ForEach-Object { "sendkey $_" }) -join "`n")) }

# 1. Démarrage normal
Detacher
$vm = Demarrer
$debut = Get-Date; $vu = $false
while (((Get-Date) - $debut).TotalMinutes -lt 20 -and -not $vm.HasExited) {
    Start-Sleep 30
    $f = Photo 'demarrage'
    $part = PartRsolve $f
    Write-Host ("{0:0.0} min : {1:P0} de l'écran aux couleurs de l'appli" -f ((Get-Date) - $debut).TotalMinutes, $part)
    if ($part -gt 0.25) { $vu = $true; break }
}
if ($vu) {
    Start-Sleep 60
    Photo 'appli' | Out-Null
    # Recherche de l'appli (clavier AZERTY dans WinPE : lettres identiques en QWERTY seulement)
    foreach ($mot in 'disque', 'boot', 'xinpe') { Commande 'sendkey ctrl-k'; Start-Sleep 2; Taper $mot; Start-Sleep 4; Photo "recherche_$mot" | Out-Null; Commande 'sendkey ret'; Start-Sleep 25; Photo "ecran_$mot" | Out-Null }
}
if (-not $vm.HasExited) { try { Commande 'quit' } catch { }; Start-Sleep 3; if (-not $vm.HasExited) { $vm.Kill() } }
$vm.WaitForExit()

# 2. Démarrage d'essai : seul le script de lancement change
Attacher
$k = Lettre 'WINPE'
$m = Join-Path $tmp 'essai-mount'; New-Item -ItemType Directory -Force $m | Out-Null
Set-ItemProperty "$k\sources\boot.wim" -Name IsReadOnly -Value $false
dism /Mount-Image "/ImageFile:$k\sources\boot.wim" /Index:1 "/MountDir:$m" | Select-Object -Last 1 | Write-Host
if ($LASTEXITCODE -ne 0) { throw 'montage de boot.wim' }
@'
@echo off
wpeinit
for %%d in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do if exist %%d:\rsolve-cle.txt set CLE=%%d:
start /wait "" X:\Rsolve\RsolveBoiteAOutils.exe --autotest %CLE%\autotest-winpe.txt
start /wait "" X:\Rsolve\RsolveBoiteAOutils.exe --captures %CLE%\captures-winpe
wpeutil shutdown
'@ | Set-Content "$m\Windows\System32\startnet.cmd" -Encoding ascii
dism /Unmount-Image "/MountDir:$m" /Commit | Select-Object -Last 1 | Write-Host
if ($LASTEXITCODE -ne 0) { throw 'enregistrement de boot.wim' }
Detacher
$vm = Demarrer
$debut = Get-Date
while (((Get-Date) - $debut).TotalMinutes -lt 35 -and -not $vm.HasExited) {
    Start-Sleep 15
    if ([int]((Get-Date) - $debut).TotalSeconds % 180 -lt 16 -and -not $vm.HasExited) { try { Photo 'essai' | Out-Null } catch { } }
}
$fini = $vm.HasExited
Write-Host ("Essai dans WinPE : {0} en {1:0} min" -f $(if ($fini) { 'machine éteinte normalement' } else { 'PAS TERMINÉ' }), ((Get-Date) - $debut).TotalMinutes)
if (-not $fini) { try { Commande 'quit' } catch { }; Start-Sleep 3; if (-not $vm.HasExited) { $vm.Kill() } }
$vm.WaitForExit()

Attacher
$s = Lettre 'RSOLVE'
Get-ChildItem "$s\" -Recurse -Depth 2 | Select-Object -First 40 FullName, Length | Format-Table -AutoSize | Out-String -Width 160 | Write-Host
if (Test-Path "$s\captures-winpe") { Copy-Item "$s\captures-winpe" (Join-Path $tmp 'captures-winpe') -Recurse -Force }
if (Test-Path "$s\autotest-winpe.txt") { Get-Content "$s\autotest-winpe.txt" -Encoding UTF8 | Write-Host } else { Write-Host 'Pas de résultat d''auto-test dans WinPE.' }
Detacher
if (-not $vu) { Write-Error "L'appli ne s'est pas affichée dans WinPE"; exit 1 }
if (-not $fini) { exit 1 }
