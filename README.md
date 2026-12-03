# SwapLR

Swaps the left and right channels of a speaker on Windows, for all the sound of the PC, without installing any driver.

*[Version française plus bas](#français).*

Windows has no setting to swap the channels of an audio output. SwapLR takes a detour:

1. another output with nothing plugged in (the "relay", for example the motherboard's digital output) becomes the Windows default output;
2. SwapLR captures the sound Windows sends to it and swaps left and right;
3. it plays the result on the speaker.

The volume keys keep controlling the speaker. When SwapLR is turned off, the speaker becomes the default output again.

## Usage

Download `SwapLR.exe` from the [latest release](https://github.com/Epikou/SwapLR/releases/latest), run it, choose the speaker, click **Turn on**. It needs the [.NET 9 Desktop runtime](https://dotnet.microsoft.com/download/dotnet/9.0).

Under **Advanced options**: relay output, lowest delay, start with Windows, keep running in the tray when closed, left/right test beeps, language (English, Français, Español), updates.

## Delay

| Mode | Added delay |
|---|---|
| Lowest delay (speaker in exclusive mode, 3 ms blocks) | about 9 ms |
| Shared mode | about 24 ms |

In "lowest delay" mode the speaker is reserved for SwapLR: an app set to play directly on it, instead of the default output, will be silent.

## Build

```
dotnet publish -c Release -o dist
```

Self-test (does not change the default output): `SwapLR.exe --selftest report.txt`.

---

# Français

Inverse la gauche et la droite d'une enceinte sous Windows, pour tout le son du PC, sans installer de pilote.

Windows n'a aucun réglage pour échanger les canaux d'une sortie audio. SwapLR fait donc un détour :

1. une autre sortie où rien n'est branché (le « relais », par exemple la sortie numérique de la carte mère) devient la sortie par défaut de Windows ;
2. SwapLR capte le son que Windows y envoie, échange gauche et droite ;
3. il le rejoue sur l'enceinte.

Les touches de volume continuent de régler l'enceinte. À l'arrêt, l'enceinte redevient la sortie par défaut.

## Utilisation

Télécharger `SwapLR.exe` depuis la [dernière version](https://github.com/Epikou/SwapLR/releases/latest), le lancer, choisir l'enceinte, cliquer sur **Activer**. Il faut le runtime [.NET 9 Desktop](https://dotnet.microsoft.com/download/dotnet/9.0).

Dans **Options avancées** : sortie relais, retard minimal, lancement au démarrage de Windows, réduction près de l'heure à la fermeture, bips de test gauche/droite, langue, mise à jour.

## Retard

| Mode | Retard ajouté |
|---|---|
| Retard minimal (enceinte en mode exclusif, blocs de 3 ms) | environ 9 ms |
| Mode partagé | environ 24 ms |

En mode « retard minimal », l'enceinte est réservée à SwapLR : une appli réglée pour sortir directement dessus, au lieu de la sortie par défaut, n'aura pas de son.
