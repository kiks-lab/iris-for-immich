using Microsoft.UI.Xaml.Controls;

namespace Iris;

/// La liste des nouveautés, montrée une fois après chaque mise à jour (et dans Paramètres).
static class Nouveautes
{
    public const string Version = "1.13.1";

    // L'anglais commence à la première version publiée ; l'histoire d'avant reste en français.
    const string English = """
        Version 1.13.1: sturdier and lighter.
        • Settings, pending uploads and backup state survive a crash or a power cut.
        • New photos from another device: Iris only reloads the months that changed.
        • Backup: a photo edited in place in a backed-up folder is noticed within seconds.
        • Signing out no longer waits for a large video to be read. Zooming uses less memory.

        Version 1.13.0: Iris speaks English.
        • Iris follows the language of Windows: French on a French PC, English everywhere else.
        • To choose it yourself: Settings → Iris → Language.

        Version 1.12.0: your account is better protected.
        • One question at first launch: “I am at home”. Over http (no encryption), Iris sends nothing on a network you have not recognised.
        • Anywhere else, it uses your public https address. The home backup waits.
        • Sign-in and Settings: Iris warns you before sending anything without encryption.
        • Videos: your sign-in token is no longer written in their address.
        • Settings → Account and server: “Forget these networks”.

        Version 1.11.0: manage your albums like folders.
        • Tick several albums (circle at the top left, Ctrl+click, Shift+click, Ctrl+A) to merge, export or delete them in one go.
        • Right-click an album to merge it into another one, duplicate it or pin it to the menu on the left.
        • Drop photos onto a pinned album to add them.
        • Albums page: find an album by name, sort by date, name or number of photos.
        • In an album, right-click photos → “Move to another album”.
        • Trash: “Empty trash…” deletes everything for good, after asking you.

        Version 1.10.0: manage your albums, people and API keys without leaving Iris.
        • Albums: right-click to rename (F2), describe, share, export the whole album or delete it (Delete). The photos stay. In an open album: the “…” button.
        • In an album, right-click a photo → “Use as album cover”.
        • People: right-click to name, merge or hide. “Show hidden people” lets you undo it.
        • Right-click also works on places, tags, shared links, uploads and backed-up folders.
        • Settings → API keys: see your keys, create one, choose what it can do, rename or delete it.
        • Trash: “Restore all…” button.
        """;

    const string Text = """
        Version 1.13.1 : plus solide et plus légère.
        • Réglages, envois en attente et état de la sauvegarde résistent à un plantage ou à une coupure de courant.
        • Nouvelles photos d'un autre appareil : Iris ne relit que les mois qui ont changé.
        • Sauvegarde : une photo modifiée sur place dans un dossier suivi est repérée en quelques secondes.
        • Se déconnecter n'attend plus la fin de la lecture d'une grosse vidéo. Le zoom prend moins de mémoire.

        Version 1.13.0 : Iris parle aussi anglais.
        • Iris suit la langue de Windows : français sur un PC en français, anglais ailleurs.
        • Pour choisir toi-même : Paramètres → Iris → Langue.

        Version 1.12.0 : Iris protège mieux ton compte.
        • Au premier lancement, une question : « Je suis chez moi ». En http (sans chiffrement), Iris n'envoie rien sur un réseau que tu n'as pas reconnu.
        • Ailleurs, elle passe par ton adresse publique en https. La sauvegarde à la maison attend.
        • Connexion et Paramètres : Iris prévient avant d'envoyer quoi que ce soit sans chiffrement.
        • Vidéos : ton jeton de connexion n'est plus écrit dans leur adresse.
        • Paramètres → Compte et serveur : « Oublier ces réseaux ».

        Version 1.11.0 : tes albums se gèrent comme des dossiers.
        • Coche plusieurs albums (rond en haut à gauche, Ctrl+clic, Maj+clic, Ctrl+A) pour les fusionner, les exporter ou les supprimer d'un coup.
        • Clic droit sur un album : le fusionner dans un autre, le dupliquer ou l'épingler dans le menu de gauche.
        • Glisse des photos sur un album épinglé pour les y ranger.
        • Page Albums : chercher un album par son nom, trier par date, par nom ou par nombre de photos.
        • Dans un album, clic droit sur des photos → « Déplacer vers un autre album ».
        • Corbeille : « Vider la corbeille… » efface tout pour de bon, après confirmation.

        Version 1.10.0 : gérer tes albums, tes personnes et tes clés API sans quitter Iris.
        • Albums : clic droit pour renommer (F2), décrire, partager, exporter tout l'album ou le supprimer (Suppr). Les photos restent. Dans un album ouvert : bouton « … ».
        • Dans un album, clic droit sur une photo → « Utiliser comme couverture de l'album ».
        • Personnes : clic droit pour nommer, fusionner ou masquer. « Voir les personnes masquées » permet de revenir en arrière.
        • Clic droit aussi sur les lieux, les étiquettes, les liens de partage, les envois et les dossiers sauvegardés.
        • Paramètres → Clés API : voir tes clés, en créer, choisir ce qu'elles peuvent faire, les renommer, les supprimer.
        • Corbeille : bouton « Tout restaurer… ».

        Version 1.9.5 : encore de petites choses.
        • Ranger des photos dans un album : Iris dit que c'est fait, et dans quel album.
        • Windows passe en mode sombre pendant qu'Iris est ouverte : ses questions restent lisibles.
        • Recherche : des dates « Du » et « Au » inversées sont remises dans l'ordre, au lieu de ne rien trouver.
        • Envois : un fichier vide est signalé, au lieu de créer dans Immich une photo qui ne s'ouvre jamais.
        • Les boutons « OK » et « Déverrouiller » attendent que tout soit rempli, au lieu de fermer la question sans rien faire.
        • Export coupé par une erreur : Iris dit combien de fichiers sont sortis.
        • Petite fenêtre : la recherche et le menu rétrécissent, tous les boutons restent à portée.
        • Calendriers : mois en français, semaine qui commence le lundi.

        Version 1.9.4 : les petits défauts qui restaient.
        • Partager : la fenêtre montre les photos qui partent et leur nombre. « Révoquer » montre de quel lien il s'agit.
        • Partager un album : bouton « Partager l'album… », en haut de l'album.
        • « Afficher dans la photothèque » sur une photo archivée : Iris le dit et la montre dans l'Archive.
        • « Voir sur la carte » : la photo est marquée « Cette photo ».
        • « Photos qui ressemblent » : une flèche ramène à la page d'avant, là où tu étais.
        • Ctrl + molette change la taille des vignettes partout sur la page, même sur du vide.
        • Connexion : Entrée marche depuis tous les champs.
        • Photo en grand : plus de cases noires dans la bande du bas.
        • Arrêter un export : Iris dit combien de fichiers sont sortis.
        • Recherche : un mot tapé très vite part en entier.
        • Dossier verrouillé : une photo copiée depuis ce dossier quitte le presse-papiers dès qu'il se referme, et son nom n'apparaît plus dans Envois.
        • Se déconnecter efface aussi les morceaux de carte gardés sur ce PC.

        Version 1.9.3 : beaucoup de défauts corrigés, des gênants et des petits.
        • Session expirée : Iris le dit et ne redemande que ton mot de passe. Les envois en attente repartent ensuite.
        • Photos tout juste envoyées : leur aperçu arrive tout seul, sans changer de page.
        • Serveur coupé : la photo ouverte s'affiche toute seule dès son retour.
        • Corbeille : la liste ne bouge plus quand tu jettes une photo.
        • Favoris : le cœur retire celles qui y sont déjà (une ou plusieurs), et le clic droit propose « Retirer des favoris ».
        • « Se déconnecter » demande d'abord si tu es sûr.
        • Lire le texte : les boutons restent à leur place.
        • Diaporama : une vidéo va jusqu'au bout avant de laisser la place à la suivante.
        • Description d'une photo : enregistrée pendant que tu tapes, plus seulement en quittant le champ.
        • Exporter montre où ça en est, avec un bouton « Arrêter ». Tu peux continuer à te servir d'Iris pendant ce temps.
        • Carte : elle ne devient plus noire à chaque zoom.
        • Modifier le lieu : la liste des villes est dans la fenêtre, et « Enregistrer » attend qu'un lieu soit choisi.
        • Plein écran (F11) : la photo seule quand la souris ne bouge plus ; les boutons reviennent dès qu'elle bouge. Échap sort du plein écran avant de fermer la photo.
        • Rouvrir Iris quand elle est déjà lancée : tout de suite, au lieu de 3 secondes.
        • Les messages (« Hors ligne », « nouvelles photos ») s'affichent en bas sans cacher le mois, et s'en vont tout seuls.
        • Noms d'albums sur deux lignes, pays en français, appareils sans marque en double (« Canon EOS R6 »).
        • « Photos qui ressemblent » a changé d'icône : on prenait la loupe pour un zoom.
        • Connexion : les champs ne bougent plus quand un message arrive, et « nas.local » marche sans écrire http.

        Version 1.9.2 : une grosse révision, sans nouveauté tape-à-l'œil, pour qu'Iris soit fiable.

        Tes photos
        • Supprimer pendant un diaporama jette bien la photo affichée, et pas la suivante.
        • Une retouche enregistrée se voit partout dans Iris : en grand, en vignette, à l'export et à la copie.
        • Zoomer affiche enfin la photo nette. Photo agrandie : on la déplace avec la souris.
        • Changer la date de plusieurs photos ne les met plus toutes à maintenant, et une photo prise à l'étranger garde l'heure de là-bas.
        • Doublons : un groupe coché en entier garde toujours une photo. Clic droit → « Garder celle-ci, jeter les autres du groupe ».
        • Les photos cochées ne suivent plus d'une recherche à l'autre, et le restent après un clic droit sur une autre photo ou un export annulé.
        • Corbeille : ce que tu viens de jeter est en premier, et la photo en grand a son bouton « Restaurer ».
        • Photo sans aperçu dans Immich (certains .hif) : Iris le dit et ouvre l'original si Windows sait le lire.
        • Les fichiers exportés portent la date de la photo.
        • « Ouvrir avec… » ouvre une copie rangée dans Images\Iris : ce que tu y enregistres ne se perd plus.

        Envois et sauvegarde
        • Fermer Iris pendant un envoi : elle prévient, et reprend au prochain lancement. Serveur coupé : l'envoi attend et repart seul. Bouton « Réessayer ».
        • La sauvegarde ne dit « À jour » que si tout est vraiment sur le serveur, et signale un dossier disparu.
        • Tous les formats d'Immich partent (.wmv, .mpeg, .pef, .srw…), et Iris dit ce qu'elle laisse de côté.
        • Une photo déjà dans Immich mais à la corbeille est signalée : un clic la restaure.

        Partage et vie privée
        • Partager par un lien demande toujours la durée, le mot de passe et ce qu'on montre. Les visiteurs ne peuvent plus envoyer de fichiers. Tes anciens liens qui le permettent encore sont signalés dans Partages.
        • On peut retirer le mot de passe d'un lien.
        • Dossier verrouillé : il se referme quel que soit le chemin pris pour en sortir. S'il se referme tout seul, ses photos quittent l'écran et Iris redemande le code.
        • Se déconnecter efface les photos gardées sur ce PC et ferme la session sur le serveur.

        Pages et recherche
        • Fini la photothèque vide après un rafraîchissement ou un changement de taille ; elle reste à la même place.
        • Albums, Personnes, Lieux, Étiquettes et Carte se mettent à jour à chaque ouverture (F5 et « Réessayer » aussi).
        • « lyon » trouve Lyon ; vider la case de recherche enlève les anciens résultats ; les filtres de dates comptent des jours entiers.
        • Fusionner deux personnes demande confirmation. Les messages d'erreur sont en français. Les étiquettes « Ctrl+A » ne traînent plus sur les photos.

        Au premier lancement, Iris refait ses vignettes : c'est normal si elles arrivent moins vite ce jour-là.

        Version 1.9
        • Lire le texte d'une photo, comme Google Lens : bouton « Lire le texte » (ou touche T) sur la photo en grand. Chaque ligne trouvée est encadrée : un clic la copie ; « Copier tout le texte » copie tout ; « Chercher dans mes photos » trouve les autres photos qui contiennent la ligne choisie.
        • Le texte vient d'abord d'Immich, qui l'a déjà lu sur ton serveur : rien à calculer sur le PC. Si Immich ne l'a pas encore lu, Windows le lit sur ce PC, seulement quand tu le demandes.
        • « Photos qui ressemblent » (loupe sur la photo en grand, ou clic droit) : les photos les plus proches de celle-ci dans toute ta photothèque, trouvées par Immich.
        • Pour chercher un objet dans toutes tes photos, tape-le dans la recherche (mode « Contexte ») : « vélo », « gâteau », « tour Eiffel »… La recherche d'Immich comprend maintenant le français.

        Version 1.8
        • Dossier verrouillé (menu de gauche) : des photos cachées de la photothèque, des albums, des souvenirs et des recherches, visibles seulement avec ton code à 6 chiffres (le même que dans l'appli Immich ; Iris te le fait créer la première fois).
        • Clic droit sur des photos → « Mettre dans le dossier verrouillé… » ; dans le dossier, clic droit → « Retirer du dossier verrouillé ».
        • Le dossier se reverrouille dès que tu quittes la page, que tu caches Iris, ou avec le bouton « Verrouiller ». Iris n'en garde aucune trace sur le PC (ni vignettes, ni originaux, ni « vues récemment »).

        Version 1.7
        • Recadrage refait comme dans Photos de Windows : un cadre à poignées, des formats (Libre, Original, Carré, 4:3, 3:2, 16:9…), la grille des tiers, pivoter, retourner, Réinitialiser, puis Enregistrer. Le cadre tombe juste. L'ancienne façon (tracer le cadre à la souris) reste au choix dans Paramètres → Retouche.
        • Carte : fond OpenStreetMap, sans clé, assombri en mode sombre (les tuiles sont gardées 30 jours sur le PC).
        • Nouvelle page Importations : tout ce qui arrive dans Immich (téléphone, Iris, sauvegarde de dossiers), des plus récentes aux plus anciennes.
        • Envois : un clic sur une photo envoyée l'affiche dans la photothèque.
        • Étiquettes : une vraie photo et le nombre de photos sur chaque étiquette, les plus fournies d'abord ; clic droit pour en supprimer une. Clic droit sur des photos → « Ajouter une étiquette… ».
        • Nouvelle page Partages : tous tes liens (photos et albums) avec Copier, Ouvrir, Modifier (description, mot de passe, durée) et Révoquer ; « Partager un album… ».
        • Types de médias : Vidéos et Photos animées.
        • « Récents » devient « Vues récemment ».

        Version 1.6
        • Carte : toutes tes photos géolocalisées sur une carte ; une bulle = les photos d'un endroit (clic : ses photos). Glisser pour se déplacer, molette pour zoomer. Photo en grand → « Voir sur la carte ».
        • Retouche (bouton crayon, ou clic droit → Retoucher) : pivoter, retourner, recadrer, revenir à l'original. L'original reste intact dans Immich.
        • Clic droit → « Modifier la date… » et « Modifier le lieu… » (une photo ou toutes les photos cochées). Lieu : une ville, ou des coordonnées collées.
        • Doublons : Suppr fait maintenant la fusion officielle d'Immich : la photo gardée récupère les albums et le favori des copies.
        • Nouvelles pages : Récents (vues dernièrement, ajoutées ces 30 jours), Étiquettes, Au hasard (F5 : nouveau tirage), Gros fichiers (avec la place libre du serveur).
        • Sauvegarde de dossiers (Paramètres) : les nouvelles photos et vidéos d'un dossier du PC partent seules vers Immich, à la maison seulement si tu veux.
        • Icône près de l'horloge : fermer la fenêtre peut garder Iris en fond ; lancement avec Windows ; une seule Iris à la fois.
        • Partager avec un mot de passe et une durée (clic droit).
        • Ctrl+V : envoie les fichiers copiés, ou une image copiée (capture d'écran). Ctrl+molette : taille des vignettes. Début/Fin : haut et bas de la photothèque.

        Version 1.5
        • Paramètres → Compte et serveur : « Adresse à la maison ». À la maison, Iris passe par elle : c'est plus rapide, et les vidéos de plus de 100 Mo partent enfin (l'adresse publique, derrière Cloudflare, les refuse).
        • Paramètres dit quelle adresse Iris utilise (maison ou publique).

        Version 1.4
        • Doublons : bouton « Cocher les copies en trop » : coche tout sauf la meilleure photo de chaque groupe (choisie par Immich). Rien ne part sans Suppr.
        • Photo en grand : diaporama (bouton ou touche D), une photo toutes les 4 secondes.
        • Changer de page vide la recherche et ses filtres (un filtre oublié, comme une ville, ne fausse plus la recherche suivante).
        • Recherche par le sens : le nombre affiché dit « les 250 plus proches » (le serveur rend toujours les plus proches).

        Version 1.3
        • Recherche : boutons de filtres sous le titre (Personnes, Lieu, Date, Média, Appareil, Texte dans l'image), comme sur Immich web. Chaque choix relance la recherche.
        • Nouvelle page Lieux : une carte par ville ; un clic montre toutes les photos prises là.
        • Les recherches par filtres ou par nom de fichier montrent tous les résultats (jusqu'à 5000), rangés par mois.
        • Les souvenirs du jour remarchent (ils avaient disparu avec Immich 3.4).
        • Effacer tous les filtres ramène à la photothèque.
        • Nouvelle page Doublons : les groupes de photos semblables repérés par Immich ; coche celles en trop puis Suppr.
        • Clic droit (ou photo en grand) → « Afficher dans la photothèque » : saute à la date de la photo, qui clignote.
        • Photo en grand : une pellicule de petites vignettes en bas ; un clic y saute.
        • Résultats peu nombreux rangés par année au lieu d'une photo par mois.

        Version 1.2
        • Glisser une photo hors d'Iris ne bloque plus l'appli ; plusieurs photos cochées partent ensemble.
        • Les originaux restent sur le PC (5 Go au plus) : glisser, copier ou ouvrir une photo déjà vue est immédiat.
        • En glissant depuis le plein écran, l'aperçu est la petite vignette.
        • Bouton Rafraîchir (ou F5) ; vérification automatique réglable (5 s à 1 min) dans Paramètres. Une photo supprimée ailleurs disparaît aussi.
        • Recherche : choix du mode à gauche de la barre (Contexte, Nom du fichier, Description, Texte dans l'image, Chemin complet).
        • Une recherche lancée pendant le plein écran ferme la photo et cherche tout de suite.
        • Clic droit → « Copier un lien de partage » : un lien Immich à envoyer à la famille.
        • Bouton « Tout décocher » plus visible.

        Version 1.1
        • Clic droit, glisser hors d'Iris, Maj+clic, raccourcis clavier, panneau d'infos façon Immich, tri, taille des vignettes, rafraîchissement automatique, ville avec autocomplétion, page Paramètres.
        """;

    public static Task ShowAsync() => new ContentDialog
    {
        Title = Tr("Quoi de neuf dans Iris", "What's new in Iris"),
        Content = new ScrollViewer { Content = new TextBlock { Text = Tr(Text, English), TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap }, MaxHeight = 480 },
        CloseButtonText = "OK",
        XamlRoot = MainWindow.Instance.Content.XamlRoot,
        RequestedTheme = Dialogs.Theme,
    }.ShowAsync().AsTask();

    /// Après une mise à jour : montre les nouveautés une seule fois.
    public static async Task ShowOnceAsync()
    {
        if (Prefs.Current.LastSeenVersion == Version) return;
        Prefs.Current.LastSeenVersion = Version;
        Prefs.Current.Save();
        await ShowAsync();
    }
}
