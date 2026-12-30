# Iris pour Immich

**Une vraie appli Windows, non officielle, pour [Immich](https://immich.app), la photothèque qu'on héberge soi-même.** · [Read in English](README.md)

Iris montre ta photothèque Immich dans une appli faite pour Windows (WinUI 3, C#, .NET 10), sans navigateur.

**[Télécharger la dernière version](https://github.com/kiks-lab/iris-for-immich/releases/latest)** (Windows 10 et 11, 64 bits, rien à installer)

![Un album ouvert dans Iris](docs/album.fr.jpg)

> **À savoir avant de commencer**
> - Iris parle **français et anglais**. Elle suit la langue de Windows ; tu peux en changer dans les Paramètres.
> - C'est un projet personnel, partagé tel quel.
> - Iris n'est ni faite ni approuvée par l'équipe d'Immich.
> - Garde une sauvegarde de tes photos, comme [Immich le conseille](https://docs.immich.app/administration/backup-and-restore).

## Ce qu'elle fait

- **Parcourir** : frise, souvenirs, favoris, archives, personnes, lieux, étiquettes, carte, captures d'écran et vidéos.
- **Chercher** : par description, texte dans les photos, personne, lieu, appareil, date et nom de fichier.
- **Albums** : en cocher plusieurs pour les fusionner, les exporter ou les supprimer ; dupliquer, partager, épingler dans le menu, y glisser des photos.
- **Envoyer** : glisser des fichiers, les coller, ou laisser Iris suivre des dossiers et les sauvegarder.
- **Sortir** : glisser une photo vers une autre appli, la copier, l'ouvrir avec un autre programme ou exporter les originaux.
- **Retoucher** : recadrer, tourner, retourner. Immich garde l'original intact.
- **Ranger** : doublons, photos similaires, corbeille, dossier verrouillé.
- **Gérer** : liens de partage et clés API.

![La page Albums](docs/albums.fr.jpg)

## Ce qu'il faut

- Windows 10 version 2004 ou plus récent, ou Windows 11, en 64 bits (x64)
- Un serveur Immich 3.x, avec un compte e-mail et mot de passe (pas encore de connexion OAuth)

Iris a été faite pour Immich 3.4.2. Immich 4 n'a pas encore été essayé.

## L'installer

1. Télécharge le `.zip` de la [dernière version](https://github.com/kiks-lab/iris-for-immich/releases/latest).
2. Extrais tout le dossier, puis ouvre `Iris.exe`.
3. Entre l'adresse de ton serveur Immich, ton e-mail et ton mot de passe.

L'appli n'est pas signée : Windows peut afficher un avertissement la première fois. Choisis **Informations complémentaires**, puis **Exécuter quand même**. Si le Contrôle intelligent des applications est activé, Windows peut la bloquer complètement.

Pour la mettre à jour, ferme Iris et remplace le dossier : tes réglages restent. Le lancement avec Windows ne marche qu'avec la version installée, décrite plus bas.

## La fabriquer

```powershell
git clone https://github.com/kiks-lab/iris-for-immich.git
cd iris-for-immich
powershell -ExecutionPolicy Bypass -File .\iris.ps1 lancer
```

La première fois, le script télécharge le kit .NET 10 et les composants dans le dossier `.outils`, puis fabrique et ouvre Iris. Rien n'est installé sur le PC.

Pour avoir Iris dans le menu Démarrer :

```powershell
powershell -ExecutionPolicy Bypass -File .\iris.ps1 paquet
powershell -ExecutionPolicy Bypass -File .\iris.ps1 installer
```

`paquet` crée un certificat de signature sur ton propre PC, et `installer` demande à Windows de lui faire confiance (fenêtre administrateur, une seule fois). N'installe jamais un certificat envoyé par un inconnu.

## Sécurité et vie privée

- Ton mot de passe n'est jamais enregistré. Le jeton de session est gardé dans le coffre de Windows.
- En `http://` simple, Iris n'envoie le jeton que sur les réseaux que tu as déclarés comme les tiens. Ailleurs, elle passe par ton adresse `https://`.
- Aucune statistique envoyée. Iris parle à ton serveur Immich, et à OpenStreetMap pour le fond de carte quand tu ouvres la carte.
- Les vignettes et les originaux récents sont gardés sur le PC, sans chiffrement en plus. Une photo du dossier verrouillé n'y passe que si tu la copies, la glisses ou l'ouvres ailleurs, et elle est effacée quand le dossier se referme.

Tu as trouvé un problème de sécurité ? Signale-le en privé dans l'onglet **Security** de ce dépôt, pas dans un message public.

## Organisation

| Chemin | Rôle |
|---|---|
| `Iris/` | L'appli. `Immich.cs` est le client de l'API, écrit à la main. |
| `Iris.Verif/` | Petites vérifications sans interface : `.\iris.ps1 verifier` |
| `iris.ps1` | Fabriquer, vérifier, empaqueter, installer |

Le code a été écrit avec Claude, l'IA d'Anthropic, dirigé et essayé tous les jours par l'auteur.

## Licence

[AGPL-3.0](LICENSE), comme Immich. Données de carte © [contributeurs OpenStreetMap](https://www.openstreetmap.org/copyright).
