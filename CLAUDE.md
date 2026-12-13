# Rsolve Boîte à outils : repères pour travailler sur le code

Boîte à outils de dépannage Windows pour technicien, en **WinForms .NET Framework 4.8**, un seul exe, qui tourne sous Windows **et dans WinPE**. Le README décrit les modules côté utilisateur.

## Organisation

- `src/RsolveBoiteAOutils/Core/` : outils communs. `Runner` (lancer sfc, dism, diskpart… et lire leur sortie), `Wmi`, `Fmt` (formats français), `Env` (WinPE, dossiers de données), `InterventionLog` (journal de séance repris dans le rapport), `Operations` (opérations longues en cours), `SafetyRules` (règles de sécurité pures, testées).
- `Disks/` : SMART/NVMe, score de santé, firmwares, test de surface et de vitesse, partitions (diskpart).
- `Perf/` : capteurs LibreHardwareMonitor + PawnIO, overlay RTSS, benchmark PresentMon.
- `Pilotes/` : moteur repris de Rsolve Pilotes (namespace `RsolvePilotes.*`) : Windows Update, Catalogue, sauvegardes, mise à jour de l'appli, `Security.cs` (dossiers temporaires protégés, signatures, empreintes).
- `Modules/` : un écran par module (`ModuleView`), déclaré dans `UI/MainForm.cs` (`AddModule`, avec `winpe: false` si le module n'a pas de sens dans WinPE).
- `UI/` : thème sombre Rsolve (`Theme`, `Card`, `RButton`, `VStack`, `Ui.*`), `Dialogs` (saisie, choix, confirmations).
- `tests/Logique/` : tests de la logique pure, compilés en .NET 8 (liste des fichiers inclus dans `Logique.csproj`).
- `winpe/Creer-cle-WinPE.ps1` : création de la clé WinPE (intégré dans l'exe comme ressource).

## Conventions

- Textes de l'interface, commentaires et messages de commit **en français simple**, tutoiement, sans jargon inutile (le README et les modules montrent le ton).
- Garder le style existant : `Ui.Label`, `Ui.Muted`, `Card`, `RButton`, `Dialogs.*`, `Safe(...)` pour revenir sur le fil de l'interface, `Log(...)` vers la console du module.
- Ce qui est fait pendant la séance va dans `InterventionLog.Add(...)` (repris dans le rapport d'intervention).
- Toute opération longue ou qui écrit sur un disque : `using (Operations.Begin("nom")) { … }` pour que la fermeture de la fenêtre demande confirmation.
- Pas de nouvelle dépendance NuGet sans raison forte (un seul exe, DLL intégrées via `EmbeddedLibs`).
- Toujours penser WinPE : pas de profil utilisateur, X: est un disque en mémoire, le Windows du client n'est ni « boot » ni « system ».

## Sécurité (ne pas affaiblir)

- L'appli tourne en administrateur : scripts et exécutables téléchargés uniquement dans `SecureTemp.NewDirectory`, jamais dans le TEMP de l'utilisateur.
- Téléchargements en HTTPS ; vérification de signature (`Authenticode.IsSignedBy`) ou d'empreinte (`TrustStore`, SHA-256 de la release).
- Écriture disque : confirmation, et pour les opérations destructrices **mot à retaper** (`Dialogs.ConfirmTyped`). Partitions de Windows protégées, contrôle de la partition visée avant formatage/suppression (`VerifySelection`), jamais le lecteur d'où tourne l'appli.
- Nettoyage : ne jamais suivre les liens (jonctions), ne jamais vider une racine de disque.
- Une ligne de script diskpart ne doit jamais contenir de retour à la ligne ; noms de volume passés par `SafeLabel`.

## Compiler et tester

- Sur GitHub : `build.yml` (main : tests, compilation, release) et `verif.yml` (autres branches : tests et compilation, sans release).
- Tests : `dotnet run --project tests/Logique/Logique.csproj -c Release` (marche aussi sous Linux). Une règle pure nouvelle va de préférence dans `Core/SafetyRules.cs` (ou un fichier sans dépendance Windows) avec ses tests dans `tests/Logique/Program.cs`.
- Compiler sous Linux (vérification seulement) : le SDK Ubuntu n'a pas le SDK WindowsDesktop. Faire une copie du csproj sans `<UseWindowsForms>` en ajoutant les références `System.Windows.Forms`, `System.Drawing`, `System.Net.Http`, `System.IO.Compression`, `System.IO.Compression.FileSystem`, `System.Security`, `System.ServiceProcess`, `System.Xml.Linq`, puis `dotnet build` (le paquet `Microsoft.NETFramework.ReferenceAssemblies` fournit le reste). Ne pas commiter cette copie.
- Rien ne remplace un essai sur un vrai PC (et dans WinPE) pour ce qui touche aux disques, aux pilotes et à WMI.
