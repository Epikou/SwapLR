# SwapLR : langues de l'interface

## Intention
SwapLR est publiée sur un dépôt public mais n'existe qu'en français. L'interface devient multilingue, anglais par défaut.

## Objectifs
- Trois langues : English, Français, Español (comme BtAudioLink).
- Anglais à la première installation.
- Changement de langue immédiat, sans redémarrage, depuis « Options avancées ».
- Tous les textes visibles sont traduits : fenêtre, menu et bulle près de l'heure, états, erreurs du moteur, messages de mise à jour.

## Hors périmètre
- Détection de la langue de Windows.
- Traduction du rapport d'auto-test (outil de développement).

## Contraintes
- Les réglages existants de l'auteur n'ont pas de langue enregistrée : son installation est mise sur « fr » à la main pour que rien ne change chez lui.
- La mise à jour automatique doit continuer de fonctionner (asset `SwapLR.exe`).

## Approches
1. **Dictionnaire en code, repris de BtAudioLink (retenue).** Un fichier `Loc.cs` avec un tuple (En, Fr, Es) par clé. Simple, cohérent avec l'autre appli, une quarantaine de textes.
2. Fichiers de ressources .resx et satellites. Plus lourd, complique l'exécutable en un seul fichier, sans bénéfice à cette taille.
3. Fichiers JSON externes. Permettrait d'ajouter des langues sans recompiler, mais ajoute des fichiers à côté de l'exécutable et casse la mise à jour par simple remplacement.

## Conception
- `Loc.cs` : `Loc.Language`, `Loc.Languages`, `Loc.T(clé, args)`.
- `Settings.Language` (défaut « en »).
- Le moteur lève des erreurs par clé (`Loc.T`) au lieu de phrases en dur.
- `MainWindow.ApplyLanguage()` pose tous les textes ; les listes de périphériques sont rechargées (le suffixe « désactivée » est traduit).
- Pastilles de langue dans les options avancées, au-dessus des boutons de mise à jour.
- `Tray` reconstruit son menu quand la langue change.
- README : anglais d'abord, français ensuite.
- Version 1.2.0, publiée sur GitHub.

## Choix de l'auteur du code (à corriger si besoin)
- Espagnol inclus par cohérence avec BtAudioLink.
- README anglais en premier.
