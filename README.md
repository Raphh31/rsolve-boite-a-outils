# Rsolve Boîte à outils

Boîte à outils de diagnostic et de dépannage Windows, faite pour tourner sous Windows **et dans WinPE**.
WinForms .NET Framework 4.8, thème sombre Rsolve, un seul exe.

Tout est sombre : la barre de titre, les barres de défilement, les boîtes de message, les menus et les listes. L'affichage suit la mise à l'échelle de Windows (125 %, 150 %…).
Les rapports HTML s'affichent aussi en sombre ; ils redeviennent blancs à l'impression et en PDF, pour le client.

## Télécharger

Onglet **Releases** : `RsolveBoiteAOutils.exe`. Chaque push sur `main` recompile l'exe.
Lancé depuis une clé USB en FAT32 ou exFAT, Windows ne bloque normalement pas l'exe (SmartScreen).
Mise à jour intégrée : un bouton apparaît en bas du menu quand une nouvelle version sort (le repo doit être **public**).

## Modules

Le menu suit le déroulé d'un dépannage : **Bilan** et **Scénarios** pour commencer, puis trois blocs
(**Diagnostiquer**, **Réparer**, **Sauver et installer**), et **Fin d'intervention** toujours en bas.

**Ctrl+K** (ou la case en haut du menu) : tape « son », « imprimante » ou « écran bleu », l'appli ouvre le bon écran au bon endroit.
Une opération en cours est rappelée dans le menu, empêche la mise en veille du PC et demande confirmation si tu fermes l'appli.
La séance (client, notes, bilan de départ, journal) est gardée 3 jours : un redémarrage au milieu ne fait rien perdre.

| Module | Ce qu'il fait | WinPE |
|---|---|---|
| **Bilan** | Tour du PC en un clic, vert / orange / rouge : disques (avec alerte firmware), espace libre, RAM, **version de Windows encore supportée ou non**, activation, antivirus, mises à jour, redémarrage en attente, TPM et Secure Boot, **périphériques sans pilote**, **températures au repos**, **BitLocker** (chiffré, suspendu, verrouillé : noter la clé avant de toucher au BIOS), **points de restauration**, démarrage, plantages, batterie. **Certificats Secure Boot 2023**. Les points sont vérifiés en parallèle, avec un délai maximum chacun ; un bouton **corriger** mène au bon écran, et « Copier le résumé » donne un texte à coller. **Journal de séance** rempli tout seul (tests de surface, de vitesse, de chauffe, benchmark, pilotes, nettoyage, réparations, sauvegarde) et **rapport d'intervention** client en HTML avec logo et tes coordonnées, ou en PDF. **Fiche du PC** retrouvée par son numéro de série (BIOS, sinon carte mère, sinon UUID) : nom du client et **passages précédents** reviennent tout seuls | Oui (partiel) |
| **Scénarios** | Les situations de tous les jours en un clic, étapes décochables, résultat vert / orange / rouge par étape. **PC lent** : disques (santé, Windows sur disque dur), espace, RAM et programmes gourmands, processeur au repos, températures, démarrage, antivirus en double, redémarrage, mode d'alimentation, nettoyage sans risque, puis pistes classées. **PC neuf à préparer** : point de restauration, applis préinstallées retirées, logiciels de base (liste à choisir), pilotes sûrs, mises à jour Windows (sans changement de version), mise à jour des logiciels, nettoyage. **Avant réinstallation** : données de tous les comptes, pilotes, licence Windows (clé du BIOS), liste des logiciels + fichier `winget import` + logiciels payants à demander au client, imprimantes, Wi-Fi (sur accord), clé BitLocker, le tout dans un seul dossier avec un LISEZMOI. Arrêt possible entre deux étapes, redémarrage avec reprise | Non |
| **Disques** | Santé façon Hard Disk Sentinel / CrystalDiskInfo : score, température, heures, données écrites, usure SSD, secteurs réalloués/instables, attributs SMART (SATA, **y compris derrière la plupart des docks USB**, avec le vrai modèle du disque) et journal NVMe, partitions, rapport HTML. **Évolution depuis ton dernier passage** sur ce PC (+8 secteurs réalloués…). **Test de surface** en lecture seule (carte des temps de réponse, zones illisibles, zones lentes relues avant de conclure, test rapide). **Test de vitesse** façon CrystalDiskMark avec avis selon le type de disque. **Alerte firmware** pour les SSD connus pour un défaut grave (Samsung 980/990 PRO, WD SN770/SN580/SN5000, Crucial m4, 840 EVO) | Oui |
| **Partitions** | Carte graphique des disques, changer la lettre, formater, agrandir, réduire, créer, supprimer, initialiser, effacer un disque, convertir le disque de Windows de MBR en GPT (mbr2gpt), **déplacer la partition de récupération** qui empêche d'agrandir C:, remettre en ligne un disque cloné. Partitions de Windows protégées | Oui |
| **Pilotes** | Moteur de Rsolve Pilotes : Windows Update, Catalogue Microsoft, pilotes manquants, **pilotes à risque jamais cochés d'office** (son, disque, BIOS, facultatifs), **contrôle après installation avec retour automatique au pilote d'avant**, carte graphique AMD/NVIDIA/Intel, carte mère, sauvegarde avant installation. Ignorer une version ou un périphérique (clic droit), **retour à une version précédente**, sauvegarde / restauration de tous les pilotes (avant réinstallation), historique | Non |
| **Performances** | Capteurs en direct (températures, charge, fréquences, conso, VRAM) avec courbes et enregistrement CSV. **Overlay en jeu** façon Afterburner via RTSS. **Benchmark** FPS / 1 % low / 0,1 % low / saccades avec PresentMon, rapport HTML et historique pour comparer. **Test de chauffe** du processeur avec avis sur le refroidissement. Liste de tous les capteurs | Non |
| **Sauvegarde** | Données du client avant réinstallation : dossiers perso, **OneDrive (tous les comptes, Bureau/Documents redirigés détectés)** sans télécharger les fichiers en ligne, profils des navigateurs, **messagerie et notes** (Outlook .pst, signatures, Thunderbird, Pense-bêtes), Wi-Fi, liste des logiciels. **Dossiers hors des emplacements habituels** (C:\Photos, Users\nom\Projets…) signalés ou copiés. Les dossiers **déplacés** (Documents sur D:…) sont suivis, les fichiers **ouverts** sont copiés grâce à une photo instantanée du disque, la place est vérifiée avant de commencer, puis **chaque fichier est contrôlé** ; ce qui manque est écrit dans « Fichiers NON copiés.txt ». Restauration dans le nouveau compte | Oui |
| **Image et clonage** | Capture d'une partition en .wim (avec contrôle de la place) et restauration (DISM + bcdboot, choix de l'édition pour un install.wim d'ISO Windows). **Clonage d'un disque vers un plus grand ou un plus petit** : seules les zones utilisées sont copiées, C: s'agrandit pour remplir le nouveau disque, contrôle final possible ; les zones abîmées sont relues secteur par secteur pour en perdre le moins possible | Oui (conseillé) |
| **Plantages** | Écrans bleus (codes expliqués, une seule ligne par plantage), arrêts brutaux, erreurs disque, matérielles (WHEA) et du pilote graphique, logiciels qui plantent, minidumps, pistes de résolution | Oui (journaux du Windows installé) |
| **Réparations** | **Point de restauration** en un clic (active la protection du système si besoin), DISM puis SFC avec le **résultat expliqué**, **petits soucis de Windows** (menu Démarrer, icônes, Store, recherche), réinitialisation Windows Update et réseau (réglages sauvegardés avant), **analyse antivirus Microsoft Defender** (rapide, complète, hors ligne avec redémarrage, menaces listées), **file d'impression débloquée**, analyse du disque. WinPE : réparation du démarrage **sur le bon disque** (jamais sur ta clé), annulation des mises à jour bloquées, chkdsk et SFC hors ligne, choix du Windows s'il y en a plusieurs | Oui |
| **Périphérique disparu** | Plus de son, plus de Wi-Fi, Bluetooth absent après une mise à jour : diagnostic en clair (matériel qui n'est plus détecté et depuis quand, en panne, désactivé, services arrêtés, pilote installé par Rsolve, puce son disparue à cause du pilote Intel Smart Sound) puis réparation dans l'ordre : point de restauration, services, réactivation, nouvelle détection, réinstallation de l'appareil, pilote manquant cherché en ligne, **pilote d'avant encore sur le PC**. S'arrête dès que ça remarche. Raccourcis dans Pilotes et Réparations | Non |
| **Nettoyage** | Temporaires (ceux de moins de 24 h sont gardés, comme le fait Windows), cache Windows Update, caches des navigateurs, rapports d'erreurs, miniatures, restes d'installation de pilotes, MEMORY.DMP, corbeille, Windows.old, nettoyage des composants. **Ce qui prend de la place** : les plus gros dossiers et fichiers, sans rien supprimer | Non |
| **Démarrage** | Programmes et tâches lancés à l'ouverture de session, avec leur éditeur ; ceux qui paraissent louches sont signalés. Activation / désactivation, plusieurs à la fois | Non |
| **Logiciels** | Logiciels installés, repérage des inutiles, désinstallation. **Pack d'installation winget** (Chrome, 7-Zip, VLC…), mise à jour de tous les logiciels, retrait des applis préinstallées (Candy Crush, TikTok…) | Non |
| **Réseau** | Cartes réseau, **qualité du Wi-Fi** (signal, bande, débit négocié), diagnostic pas à pas (box, internet, **pertes**, DNS, HTTPS, **horloge décalée, proxy, fichier hosts**), test de débit descendant et montant sur 4 connexions | Oui |
| **Système** | Infos du PC (à copier d'un clic), **barrettes de RAM et conseils d'ajout**, **compatibilité Windows 11**, clé Windows du BIOS et activation, santé batterie, test mémoire | Partiel |
| **Fin d'intervention** | Retire ce que la boîte à outils a laissé sur le PC : **PawnIO et RTSS seulement s'ils ont été installés pendant ton passage** (déjà présents avant : laissés), outils téléchargés hors de la clé, dossiers de travail, clé Rsolve du registre. Refait un bilan pour l'état au départ, puis range le **rapport final** (avec « ce qui s'est amélioré ») dans la fiche du client. Contrôle du chiffrement de la clé | Oui |
| **Clé WinPE / Outils WinPE** | Sous Windows : **crée la clé USB ou l'ISO** directement (installe les outils de Microsoft au besoin). Dans WinPE : invite de commandes, bloc-notes, registre, clavier AZERTY, réseau, charger un pilote (drvload), injecter des pilotes dans le Windows installé, BitLocker (état, déverrouillage), redémarrer / éteindre | Oui |

## Créer la clé WinPE

Depuis **ton** PC (pas chez un client), dans la boîte à outils : **Clé WinPE**.

1. **Installer les outils Microsoft** : Windows ADK et son module WinPE, téléchargés chez Microsoft (signature vérifiée), environ 2 Go. Une seule fois.
2. **Écrire sur une clé USB** (entièrement effacée, mot à retaper) ou **Créer une ISO**, à poser sur une clé **Ventoy**.

Sur une clé de 8 Go ou plus, une deuxième partition « RSOLVE » garde tes fiches clients, rapports et sauvegardes : le reste de WinPE vit en mémoire et disparaît à l'arrêt. L'appli le rappelle si elle ne trouve pas où écrire.
La clé lance la version rangée dans son dossier `Rsolve` : ouvre-la une fois sous Windows pour la mettre à jour, pas besoin de refaire la clé.
La case « Ajouter les pilotes de stockage et de réseau de ce PC » sert pour un PC dont le disque ou le Wi-Fi n'est pas vu dans WinPE (Intel VMD/RST, RAID).

En ligne de commande : « Garder le script dans un dossier », puis en PowerShell admin `.\Creer-cle-WinPE.ps1 -Cle E`, `-Iso D:\Rsolve-WinPE.iso` ou `-Pilotes D:\Pilotes`.

Composants ajoutés : WMI, .NET, Scripting, PowerShell, StorageWMI, DismCmdlets, EnhancedStorage, SecureStartup (BitLocker), FMAPI. Langue, clavier et fuseau horaire français. La clé démarre avec les certificats Secure Boot 2023 quand l'ADK le permet. La boîte à outils se lance au démarrage.

## Sécurité des opérations

- Lecture seule par défaut (santé, test de surface, bilan, plantages).
- L'appli tourne en administrateur, donc rien de ce qu'elle lance ne passe par un endroit modifiable par un autre programme : scripts diskpart, installeurs et pilotes téléchargés vont dans un dossier temporaire réservé aux administrateurs (Windows\Temp), les bibliothèques intégrées sont chargées en mémoire sans fichier, PresentMon n'est relancé que s'il est signé par Intel ou identique à celui téléchargé (empreinte gardée dans le registre machine).
- **Mise à jour intégrée** : téléchargement seulement depuis ce dépôt, empreinte SHA-256 publiée avec chaque release et vérifiée, identité et version de l'exe contrôlées, remplacement sans script.
- **Pilotes du Catalogue Microsoft** : HTTPS en priorité, sinon signature Microsoft obligatoire sur l'archive ; un retour de version qui échoue remet automatiquement l'ancien pilote.
- Le nettoyage ne suit jamais les liens (jonctions) et passe par le Nettoyage de disque de Windows pour Windows.old.
- Partitions : avant de formater ou supprimer, diskpart doit confirmer la position exacte de la partition (pas seulement son numéro) ; noms de volume filtrés ; impossible de toucher au lecteur d'où tourne l'appli.
- Toute opération qui écrit sur un disque demande une confirmation, et les plus dangereuses demandent de **retaper un mot** (FORMATER, SUPPRIMER, EFFACER n, CLONER n, RESTAURER X).
- Les partitions de Windows (EFI, récupération, réservée) ne peuvent pas être supprimées ni formatées ; le disque du Windows en cours ne peut pas être effacé ni servir de destination de clonage.
- Avant de formater, supprimer ou restaurer une image sur un lecteur qui contient un Windows ou un dossier Users, un avertissement le rappelle (utile dans WinPE, où le Windows du client n'est pas protégé automatiquement).
- Une nouvelle partition est créée dans l'espace libre choisi (et pas dans le plus grand espace libre du disque, comme diskpart le ferait seul).
- Clonage : le nouveau disque reçoit ses propres identifiants (sinon Windows le met hors ligne ou s'emmêle), l'ancien n'est jamais modifié. Un disque de destination trop petit est refusé avant de commencer, avec la taille qui manque.
- Clonage refusé entre deux disques aux tailles de secteur différentes (512 / 4096 octets) : la table de partitions serait fausse.
- Fermer la boîte à outils pendant un clonage, une image, un formatage, une sauvegarde ou une réparation demande une confirmation.
- La mise à jour intégrée refuse une version sans empreinte SHA-256 publiée ; une signature « Microsoft » ou « Intel » doit avoir ce nom au début du certificat (pas seulement le contenir).
- Les pages web, rapports et dossiers s'ouvrent **sans les droits administrateur** (par l'Explorateur) : un navigateur lancé par l'appli n'a pas la main sur tout le PC.
- Les releases sont publiées avec l'outil officiel de GitHub, sans module tiers : personne d'autre ne peut glisser un exe dans la mise à jour.
- Les points de restauration lèvent la limite « un par 24 h » de Windows le temps de l'appel seulement, puis remettent le réglage d'origine.
- **Pilotes sûrs** : la règle du technicien, « on ne change pas un pilote qui marche quand ça peut casser ». Ces pilotes ne sont jamais cochés ni installés d'office, et la raison est écrite à côté :
  - son (puce, contrôleur, coprocesseur audio AMD, Intel Smart Sound, effets audio) ;
  - contrôleur de disque ;
  - BIOS et firmware ;
  - carte graphique (à faire avec le logiciel du fabricant) ;
  - pilotes « facultatifs » de Windows Update pour un matériel qui marche.

  Le Catalogue Microsoft ne propose plus rien pour le son, le stockage, le chipset ou le BIOS d'un matériel qui fonctionne. Il reste utilisé pour le Wi-Fi, le réseau, le Bluetooth, les caméras et les pilotes manquants. Un paquet du Catalogue n'est installé que s'il cite ce périphérique précis, et pour le son le modèle de PC exact (SUBSYS).
  Si tu coches toi-même un pilote à risque, une confirmation supplémentaire le rappelle.
- **Contrôle après chaque pilote installé** : le périphérique est relu une fois le pilote installé. S'il a disparu, s'il est en erreur, ou si le son n'a plus aucune sortie active alors qu'il en avait, le pilote d'avant est remis tout de suite et la mise à jour est masquée dans Windows Update pour qu'elle ne revienne pas. Ce contrôle vaut aussi pour le retour à une version précise et pour le scénario « PC neuf ».
- Périphérique disparu : jamais de réinstallation d'un contrôleur de stockage, d'un disque ou d'un périphérique système (sauf audio) ; un pilote d'avant n'est forcé que sur un identifiant précis (fabricant + modèle), depuis le magasin de pilotes de Windows.
- Ce que l'appli installe (PawnIO, RTSS) est noté au moment de l'installation : la Fin d'intervention ne retire que ça. Le désinstalleur de PawnIO n'est lancé que s'il est dans Program Files et signé ; celui de RTSS seulement depuis Program Files.
- Les scénarios n'installent que des pilotes signés et clairement plus récents, après point de restauration et sauvegarde des pilotes remplacés ; les mises à jour Windows laissent de côté les changements de version.
- « Avant réinstallation » : les mots de passe Wi-Fi (en clair) ne sont copiés que si tu coches l'étape ; la clé BitLocker n'est écrite que dans le dossier de sauvegarde choisi, avec la consigne de la supprimer après.

## Fiches clients

- Rangées dans `Clients\<numéro de série>\` à côté de l'exe : `fiche.txt` (client, fabricant, modèle), `historique.txt` (un passage par ligne) et les rapports. Un seul passage par séance : un nouveau rapport remplace celui de la même séance.
- Les numéros de série « bidon » des PC montés (`To be filled by O.E.M.`, `Default string`, que des zéros…) sont reconnus et remplacés par celui de la carte mère ou l'UUID.
- Ce sont des données personnelles : la Fin d'intervention et le Bilan disent si le lecteur est **chiffré avec BitLocker**. Une clé WinPE ne doit pas être chiffrée (elle ne démarrerait plus) : « Changer de dossier » range les fiches sur une deuxième clé chiffrée et y déplace les fiches existantes.

## Lecture de la santé des disques

- **SATA** : `SMART_RCV_DRIVE_DATA`, ou `IOCTL_ATA_PASS_THROUGH` en secours (valeurs + seuils).
- **NVMe** : journal de santé (page 02h) via `IOCTL_STORAGE_QUERY_PROPERTY` (Windows 10 et plus).
- **Complément** : compteurs de fiabilité de Windows (`MSFT_StorageReliabilityCounter`).
- **Dock ou boîtier USB (SATA)** : commande standard « ATA PASS-THROUGH » (norme SAT), somme de contrôle vérifiée. Pas pour les clés USB ni les boîtiers NVMe.
- Quand rien ne passe (certains boîtiers, cartes RAID), l'appli le dit clairement.

## Performances : comment ça marche

- **Capteurs** : [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 0.9.6, intégré dans l'exe. Carte graphique, mémoire et disques marchent tout de suite ; la température du processeur et les sondes de la carte mère demandent le pilote **PawnIO** (bouton dans le module : téléchargement officiel, signature vérifiée, installation silencieuse). Plus de WinRing0, que Windows Defender bloque.
- **Overlay** : Rsolve écrit son texte dans la mémoire partagée de **RivaTuner Statistics Server** (protocole du SDK officiel), c'est RTSS qui dessine dans le jeu. Rien n'est injecté par Rsolve. Ctrl+Maj+F8 pour afficher / masquer.
- **Benchmark** : [PresentMon](https://github.com/GameTechDev/PresentMon) d'Intel (MIT), téléchargé au premier usage dans `Outils`. Mesure par les événements de Windows (ETW), sans injection : aucun risque avec les anti-triche. Ctrl+Maj+F9 depuis le jeu pour démarrer / arrêter. Rapports dans `Rapports\Benchmarks`.
- **1 % low** : FPS au 99e centile des temps d'image. FPS moyen = images / durée (pas la moyenne des FPS).

## À venir

- Régénération des disques durs (réécriture des zones faibles, façon Hard Disk Sentinel)

## Tests automatiques

`tests/Logique` vérifie la logique pure (calculs du benchmark, lecture des CSV PresentMon, avis en clair, overlay RTSS, règles firmware, score de santé, avis du test de vitesse, règles de sécurité : éditeurs de signature, empreintes, nettoyage, partitions, dossiers à sauvegarder ; fiches clients : numéros de série, noms de dossier, historique, commandes de désinstallation ; comparaison avant / après des bilans ; périphériques : familles, codes d'erreur, lecture des .inf, paquet d'un autre modèle de PC refusé, choix de la version d'avant). Ils tournent à chaque compilation sur GitHub : si un test échoue, aucune release n'est publiée.

Ces tests couvrent aussi les pilotes sûrs : quels pilotes ne sont pas cochés d'office, et quand une installation est jugée ratée.

**Auto-test de l'exe sous Windows** : `RsolveBoiteAOutils.exe --autotest resultat.txt`. L'exe fait toutes ses lectures, sans rien modifier sur le PC :
- chaque point du Bilan, séparément (les erreurs ne sont plus cachées) ;
- disques et partitions ;
- pilotes installés et manquants ;
- diagnostic de chaque famille de périphériques, sorties son ;
- fiche du PC, sauvegarde, démarrage, rapport d'intervention ;
- construction de chaque écran ;
- analyse des pilotes en ligne.

Le résultat est écrit dans `resultat.txt`. GitHub le lance sur une machine Windows à chaque modification, et aucune release n'est publiée s'il échoue. Tu peux aussi le lancer sur un vrai PC (portable avec batterie, son, Wi-Fi) et m'envoyer le fichier : c'est le meilleur moyen de repérer ce qui coince sur un matériel précis.

**Essais sur disques virtuels** : `RsolveBoiteAOutils.exe --autotest-disques resultat.txt`. Crée de petits disques virtuels, y fait de vrais clonages (plus grand, plus petit, MBR), une réparation du démarrage, un déplacement de partition de récupération et une sauvegarde, compare tous les fichiers, puis supprime tout. Aucun vrai disque n'est touché. GitHub le lance à chaque modification.

**Essai de la clé WinPE** : GitHub fabrique la clé, la démarre dans une machine virtuelle à côté d'un faux PC client, vérifie que l'appli s'affiche, puis lui fait passer son auto-test dans WinPE.

Les branches autres que `main` sont aussi vérifiées (tests + compilation Windows, workflow « Vérification ») sans publier de release ; l'exe compilé est téléchargeable 7 jours dans l'onglet Actions pour l'essayer avant de fusionner.

Charte graphique : `brand/DA-Rsolve.md`. Licences des composants tiers : `THIRD-PARTY-NOTICES.md`.
