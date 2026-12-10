# Rsolve Boîte à outils

Boîte à outils de diagnostic et de dépannage Windows, faite pour tourner sous Windows **et dans WinPE**.
WinForms .NET Framework 4.8, thème sombre Rsolve, un seul exe.

## Télécharger

Onglet **Releases** : `RsolveBoiteAOutils.exe`. Chaque push sur `main` recompile l'exe.
Lancé depuis une clé USB en FAT32 ou exFAT, Windows ne bloque normalement pas l'exe (SmartScreen).

## Modules

| Module | Ce qu'il fait | WinPE |
|---|---|---|
| **Disques** | Santé façon Hard Disk Sentinel / CrystalDiskInfo : score en %, température, heures, données écrites, usure SSD, secteurs réalloués et instables, tous les attributs SMART (SATA) et le journal de santé NVMe, partitions et remplissage, rapport HTML | Oui |
| **Réparations** | SFC, DISM RestoreHealth, réinitialisation Windows Update et réseau, analyse du disque. Dans WinPE : réparation du démarrage (bcdboot) et SFC hors ligne | Oui (outils dédiés) |
| **Nettoyage** | Temporaires, cache Windows Update, rapports d'erreurs, miniatures, corbeille, Windows.old, nettoyage des composants DISM | Non |
| **Démarrage** | Programmes lancés au démarrage, activation / désactivation comme le Gestionnaire des tâches | Non |
| **Logiciels** | Logiciels installés, repérage des logiciels souvent inutiles, désinstallation | Non |
| **Réseau** | Cartes réseau (IP, passerelle, DNS), diagnostic pas à pas, test de débit | Oui |
| **Système** | Infos du PC, clé Windows du BIOS et activation, santé de la batterie, test mémoire, analyse Defender | En partie |

## Lecture de la santé des disques

- **SATA** : commandes SMART via `SMART_RCV_DRIVE_DATA`, ou `IOCTL_ATA_PASS_THROUGH` en secours (valeurs + seuils).
- **NVMe** : journal de santé (page 02h) via `IOCTL_STORAGE_QUERY_PROPERTY` (Windows 10 et plus).
- **Complément** : compteurs de fiabilité de Windows (`MSFT_StorageReliabilityCounter`).
- Boîtiers USB et cartes RAID ne transmettent souvent pas le SMART : l'appli le dit clairement.

Score : on part de 100 % et on retire des points pour chaque signe de casse (secteurs réalloués, instables, non corrigibles, erreurs NVMe, surchauffe). Un seuil fabricant dépassé plafonne le score à 10 %, l'usure d'un SSD le plafonne à sa durée de vie restante.

## WinPE

À intégrer dans l'image WinPE : composants `WinPE-WMI`, `WinPE-NetFx`, `WinPE-StorageWMI` (et `WinPE-PowerShell` pour plus tard).
L'appli détecte WinPE toute seule et adapte les modules.

## À venir

Partitions, sauvegarde des données du client, image système et clonage, températures, Pilotes, test de surface et régénération des disques, génération du WinPE.

Charte graphique : `brand/DA-Rsolve.md`.
