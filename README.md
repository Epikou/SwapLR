# SwapLR

Inverse la gauche et la droite d'une enceinte sous Windows, pour tout le son du PC, sans installer de pilote.

Windows n'a aucun réglage pour échanger les canaux d'une sortie audio. SwapLR fait donc un détour :

1. une autre sortie où rien n'est branché (le « relais », par exemple la sortie numérique de la carte mère) devient la sortie par défaut de Windows ;
2. SwapLR capte le son que Windows y envoie, échange gauche et droite ;
3. il le rejoue sur l'enceinte.

Les touches de volume continuent de régler l'enceinte. À l'arrêt, l'enceinte redevient la sortie par défaut.

## Utilisation

Télécharger `SwapLR.exe` depuis la [dernière version](https://github.com/Epikou/SwapLR/releases/latest), le lancer, choisir l'enceinte, cliquer sur **Activer**. Il faut le runtime [.NET 9 Desktop](https://dotnet.microsoft.com/download/dotnet/9.0).

Dans **Options avancées** : choix de la sortie relais, retard minimal, lancement au démarrage de Windows, réduction près de l'heure à la fermeture, bips de test gauche/droite, mise à jour.

## Retard

| Mode | Retard ajouté |
|---|---|
| Retard minimal (enceinte en mode exclusif, blocs de 3 ms) | environ 9 ms |
| Mode partagé | environ 24 ms |

En mode « retard minimal », l'enceinte est réservée à SwapLR : une appli réglée pour sortir directement dessus, au lieu de la sortie par défaut, n'aura pas de son.

## Compiler

```
dotnet publish -c Release -o dist
```

Auto-test (ne change pas la sortie par défaut) : `SwapLR.exe --selftest rapport.txt`.
