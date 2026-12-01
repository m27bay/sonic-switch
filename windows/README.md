# SonicSwitch pour Windows

Une petite application Windows pour basculer entre plusieurs VPN **SonicWall SSL VPN**. Elle pilote **SonicWall NetExtender pour Windows**, qui doit déjà être installé, via son outil en ligne de commande officiel `NECLI.exe`. Elle n’implémente pas de protocole VPN et ne remplace pas NetExtender.

Sur Windows, Mobile Connect n’offre pas d’URL Control. NetExtender reste le client SonicWall pilotable. Le comportement suit la version macOS quand c’est possible ; les différences sont listées plus bas.

## Utilisation

1. Lancer `SonicSwitch.exe`. Au premier lancement, les profils déjà enregistrés dans NetExtender sont importés (serveur, domaine, utilisateur). Le bouton **Importer les profils NetExtender** permet d’en ajouter d’autres ultérieurement.
2. Sélectionner un profil, cliquer sur le crayon, renseigner le mot de passe, puis **Enregistrer**. Pour un nouveau VPN, cliquer sur **Ajouter un VPN** et renseigner son serveur (ex. `vpn.exemple.fr:4433`), son utilisateur et son domaine (`LocalDomain` par défaut).
3. Cliquer sur **Connecter** ou **Basculer vers ce VPN**. Le VPN actif est d’abord déconnecté ; le suivant n’est lancé qu’une fois la déconnexion confirmée par NetExtender.
4. Si le serveur demande un code MFA (OTP ou jeton), SonicSwitch affiche une fenêtre de saisie et transmet le code à NetExtender. Annuler cette fenêtre arrête la tentative.
5. L’icône dans la zone de notification donne l’état et un menu pour changer de profil rapidement. Fermer la fenêtre laisse ce menu disponible. **Quitter** conserve le tunnel actif.

## Mots de passe

Les secrets sont enregistrés dans le **Gestionnaire d’identifiants Windows** (identifiants génériques `SonicSwitch:<id>`), limités à cette machine, sans itinérance. Le fichier `%APPDATA%\SonicSwitch\profiles.json` ne contient que les noms, serveurs, utilisateurs, domaines et favoris ; il est écrit de façon atomique.

Le champ de mot de passe reste masqué et vide lors des modifications : vide signifie conserver l’existant. L’option **Oublier le mot de passe enregistré** supprime le secret. Supprimer un profil retire aussi ce secret, sans modifier le profil NetExtender.

**Limite importante :** `NECLI` n’accepte le mot de passe qu’en argument (`-p`). Pendant les quelques secondes où `NECLI connect` s’exécute, ce mot de passe est donc visible dans la ligne de commande du processus pour les programmes de la même session utilisateur et pour les administrateurs. SonicSwitch ne journalise jamais cette commande.

## Différences avec la version macOS

- Client piloté : NetExtender (`NECLI.exe`) au lieu de Mobile Connect (URL Control). Pas de remplissage automatique par Accessibilité ni de copie du mot de passe : NECLI reçoit directement les identifiants.
- NetExtender ne gère qu’un tunnel à la fois et `NECLI showstatus` n’indique pas le profil connecté. SonicSwitch retient le profil qu’il a connecté ; un tunnel ouvert ailleurs apparaît comme « profil hors SonicSwitch ».
- `NECLI connect` enregistre aussi le profil (sans le mot de passe) dans la liste NetExtender.
- Les avertissements de certificat du serveur ne sont jamais acceptés automatiquement : la tentative échoue avec le message de NetExtender. Se connecter une fois avec l’interface NetExtender pour valider le certificat.
- Si aucun tunnel n’est confirmé sous deux minutes, la tentative est arrêtée et NetExtender est déconnecté. **Annuler et déconnecter** fait de même immédiatement.
- L’import ignore les profils NetExtender dont une valeur dépasse la largeur de colonne de `NECLI displayprofile` (affichage ambigu) : les créer à la main.

## Compilation et tests

Prérequis : Windows 10/11, SDK .NET 10 et SonicWall NetExtender 10.x (`C:\Program Files\SonicWall\SSL-VPN\NetExtender\NECLI.exe` ou son équivalent `Program Files (x86)`).

```powershell
cd windows
dotnet test SonicSwitch.slnx   # tests seuls
.\build.ps1                    # tests puis exécutables win-x64 et win-arm64 dans dist\windows
```

Les exécutables sont autonomes (runtime .NET inclus, un seul fichier, environ 50 Mo) et accompagnés de leur somme SHA-256. Ils ne sont pas signés : SmartScreen peut demander une confirmation au premier lancement.

Les sources sont séparées entre `SonicSwitch.Core` (profils, Gestionnaire d’identifiants, analyse de la sortie NECLI, basculement) et `SonicSwitch` (interface WinForms et zone de notification). Les tests de basculement utilisent un transport simulé et ne modifient aucune connexion réseau. Le test du Gestionnaire d’identifiants crée puis efface son propre élément temporaire.

Le workflow **Vérifications Windows** exécute les tests et conserve les exécutables pendant 7 jours. La publication automatique de versions reste pour l’instant réservée au DMG macOS.
