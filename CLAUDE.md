# Rsolve Boîte à outils : repères pour travailler sur le code

Boîte à outils de dépannage Windows pour technicien, en **WinForms .NET Framework 4.8**, un seul exe, qui tourne sous Windows **et dans WinPE**. Le README décrit les modules côté utilisateur.

## Organisation

- `src/RsolveBoiteAOutils/Core/` : outils communs. `Runner` (lancer sfc, dism, diskpart… et lire leur sortie), `Wmi`, `Fmt` (formats français), `Env` (WinPE, dossiers de données), `InterventionLog` (journal de séance repris dans le rapport), `Operations` (opérations longues en cours), `SafetyRules` (règles de sécurité pures, testées), `Check` (un point vérifié, comparaison avant / après), `ClientFiles` + `ClientRules` (fiches clients par numéro de série, historique), `Footprint` (ce que l'appli installe, pour la Fin d'intervention), `WindowsUpdates` (mises à jour Windows par l'API officielle), `SessionData` (séance gardée 3 jours), `ActionIndex` (recherche Ctrl+K), `Winget`, `KnownFolders` (Documents déplacés), `Snapshot` (photo instantanée, fichiers ouverts), `LogRules` / `CrashRules` (lecture des journaux, testées).
- `Modules/PcChecks.cs` : toutes les vérifications du Bilan, une méthode par point (réutilisées par les scénarios). `Modules/Session.cs` : client, notes, premier et dernier bilan partagés entre Bilan, Scénarios et Fin d'intervention. `Modules/InterventionReport.cs` : le rapport HTML. `Modules/BackupJob.cs` : moteur de sauvegarde sans interface (module Sauvegarde et scénario « Avant réinstallation »).
- `Disks/` : SMART/NVMe, score de santé, firmwares, test de surface et de vitesse, partitions (diskpart). `DiskTables` (GPT/MBR et plan de clonage, pur et testé), `DiskCloner`, `BootRepair`, `RecoveryMover`, `UsbDock` (SMART à travers un dock USB), `DiskHistory` (évolution entre deux passages).
- `Perf/` : capteurs LibreHardwareMonitor + PawnIO, overlay RTSS, benchmark PresentMon.
- `Pilotes/` : moteur repris de Rsolve Pilotes (namespace `RsolvePilotes.*`) : Windows Update, Catalogue, sauvegardes, mise à jour de l'appli, `Security.cs` (dossiers temporaires protégés, signatures, empreintes).
- `Modules/` : un écran par module (`ModuleView`), déclaré dans `UI/MainForm.cs` (`AddModule`, avec `winpe: false` si le module n'a pas de sens dans WinPE), rangé dans un des blocs du menu (`AddSection` : Diagnostiquer, Réparer, Sauver et installer). `MainForm.Current.Open("Titre")` ouvre un autre module.
- `UI/` : thème sombre Rsolve (`Theme`, `Card`, `RButton`, `VStack`, `Ui.*`), `Dialogs` (saisie, choix, confirmations), `Fields` (`DarkTextBox`, `LogBox`, `DarkGrid`), `Scaling` (mise à l'échelle), `PathPicker` (choix de dossier, marche aussi dans WinPE).
  `DarkWindows` assombrit ce que Windows dessine lui-même (barre de titre, barres de défilement, barres de progression) ; `DarkMessageBox` remplace `MessageBox`.
- `tests/Logique/` : tests de la logique pure, compilés en .NET 8 (liste des fichiers inclus dans `Logique.csproj`).
- `winpe/Creer-cle-WinPE.ps1` : création de la clé WinPE (intégré dans l'exe comme ressource). PowerShell 5.1, UTF-8 avec BOM et fins de ligne Windows.
- `SelfTest.cs` (`--autotest`), `SelfTestDisks.cs` (`--autotest-disques`, vrais essais sur disques virtuels), `Captures.cs` (`--captures dossier [--echelle=1.5]`, image de chaque écran).
- Partagés avec le repo `rsolve-pilotes` (à recopier là-bas quand ils changent) : `Pilotes/` (services, `Security.cs`, `SignatureRules.cs`, `DesktopShell.cs`, `Helpers.cs`) et `Core/ReportStyle.cs`.

## Conventions

- Textes de l'interface, commentaires et messages de commit **en français simple**, tutoiement, sans jargon inutile (le README et les modules montrent le ton).
- Garder le style existant : `Ui.Label`, `Ui.Muted`, `Card`, `RButton`, `Dialogs.*`, `Safe(...)` pour revenir sur le fil de l'interface, `Log(...)` vers la console du module.
- Tailles en pixels : écrites pour 100 %, les contrôles sont agrandis tout seuls quand ils arrivent dans une fenêtre. Une taille calculée ou dessinée à la main passe par `Scaling.Px(...)`.
- Vider un panneau : `Ui.Empty(panneau)` (libère les contrôles), jamais `Controls.Clear()`.
- Journal d'un module : `LogBox.Line(...)`, utilisable depuis n'importe quel fil.
- Ouvrir une page web, un dossier ou un rapport : `Runner.Open` (sans droits administrateur). Un outil de Windows qui a besoin des droits : `Runner.Tool`.
- Nouvelle carte utile à retrouver : l'ajouter dans `ActionIndex` (l'autotest vérifie qu'elle existe). Nouveau point du Bilan réparable ici : `Check.FixFor`.
- Rien de blanc à l'écran :
  - Boîtes de message : `DarkMessageBox.Show(...)`. Jamais `MessageBox.Show`, sauf dans le rapport de plantage de `Program.cs`.
  - Contrôles : `Ui.Check` (case à cocher), `DarkCombo` (liste déroulante), `Ui.Menu()` (menu contextuel), `Ui.Tips()` (infobulles).
  - Nouvelle fenêtre : appeler `DarkWindows.Apply(this)` dans le constructeur. Les `Dialogs` le font déjà.
  - Rapport HTML : finir le `<style>` par `ReportStyle.DarkScreenCss`. Le rapport est alors sombre à l'écran et blanc à l'impression. `ReportStyle.LogoTags()` donne le logo adapté à chaque cas.
- Ce qui est fait pendant la séance va dans `InterventionLog.Add(...)` (repris dans le rapport d'intervention).
- Tout ce que l'appli installe sur le PC du client est noté avec `Footprint.Remember(...)` (seulement s'il n'y était pas avant) et doit pouvoir être retiré par la Fin d'intervention (`EndModule.Detect`).
- Toute opération longue ou qui écrit sur un disque : `using (Operations.Begin("nom")) { … }` pour que la fermeture de la fenêtre demande confirmation.
- Pas de nouvelle dépendance NuGet sans raison forte (un seul exe, DLL intégrées via `EmbeddedLibs`).
- Police : toujours par `Theme.F(...)` (dans WinPE, `UiFonts` remplace une police absente ou affichée en italique).
- Toujours penser WinPE : pas de profil utilisateur, X: est un disque en mémoire, le Windows du client n'est ni « boot » ni « system ».

## Sécurité (ne pas affaiblir)

- L'appli tourne en administrateur : scripts et exécutables téléchargés uniquement dans `SecureTemp.NewDirectory`, jamais dans le TEMP de l'utilisateur.
- Téléchargements en HTTPS ; vérification de signature (`Authenticode.IsSignedBy`) ou d'empreinte (`TrustStore`, SHA-256 de la release).
- Écriture disque : confirmation, et pour les opérations destructrices **mot à retaper** (`Dialogs.ConfirmTyped`). Partitions de Windows protégées, contrôle de la partition visée avant formatage/suppression (`VerifySelection`), jamais le lecteur d'où tourne l'appli (`Env.IsOwnDrive`).
- Nettoyage : ne jamais suivre les liens (jonctions), ne jamais vider une racine de disque.
- Dossiers passés à robocopy : `SafetyRules.QuoteFolder` (racine « F:\ » comprise).
- Pilotes :
  - Une mise à jour risquée n'est jamais cochée ni installée d'office : `DeviceRules.UpdateCaution` (son, disque, BIOS, carte graphique, facultatifs) et `CatalogSkips`.
  - Toute installation de pilote passe par `Engine.Install` / `InstallVersion`, qui contrôlent le périphérique avant et après (`DriverGuard`) et remettent le pilote d'avant si ça casse. Ne pas installer de pilote en contournant ce contrôle.
- Une ligne de script diskpart ne doit jamais contenir de retour à la ligne ; noms de volume passés par `SafeLabel`.

## Compiler et tester

- Étapes longues de `verif.yml`, demandées dans le message du commit : `[captures]` (images de tous les écrans, aussi dans le journal en Base64) `[winpe]` (fabrique vraiment une ISO et une clé avec l'ADK) et `[winpe] [vm]` (démarre en plus cette clé dans une machine virtuelle Hyper-V, avec un faux PC client : auto-test et captures DANS WinPE, voir `.github/scripts/essai-winpe.ps1`). À mettre quand on touche à l'interface, au script WinPE ou à un module qui sert dans WinPE. `[sans-disques]` saute les essais sur disques virtuels.

- Sur GitHub : `build.yml` (main : tests, compilation, release) et `verif.yml` (autres branches : tests et compilation, sans release).
- Tests : `dotnet run --project tests/Logique/Logique.csproj -c Release` (marche aussi sous Linux). Une règle pure nouvelle va de préférence dans `Core/SafetyRules.cs` (ou un fichier sans dépendance Windows) avec ses tests dans `tests/Logique/Program.cs`.
- Compiler sous Linux (vérification seulement) : le SDK Ubuntu n'a pas le SDK WindowsDesktop. Faire une copie du csproj sans `<UseWindowsForms>` en ajoutant les références `System.Windows.Forms`, `System.Drawing`, `System.Net.Http`, `System.IO.Compression`, `System.IO.Compression.FileSystem`, `System.Security`, `System.ServiceProcess`, `System.Xml.Linq`, puis `dotnet build` (le paquet `Microsoft.NETFramework.ReferenceAssemblies` fournit le reste). Ne pas commiter cette copie.
- Rien ne remplace un essai sur un vrai PC (et dans WinPE) pour ce qui touche aux disques, aux pilotes et à WMI.
