# BatteryBar

La batterie de ta souris, de tes manettes et de tes autres périphériques, juste à côté de l'heure dans la barre des tâches de Windows 11.

![BatteryBar dans la barre des tâches](docs/barre.png)

*English: BatteryBar shows the battery level of your mouse, controllers, headsets and other devices next to the clock in the Windows 11 taskbar, on the screen of your choice. The interface is in French only for now.*

## Ce que ça fait

- Affiche les pourcentages sur l'écran de ton choix, sur 1, 2 ou 3 lignes.
- Lit la batterie sans le logiciel du fabricant : pas besoin d'ouvrir Razer Synapse.
- Tu choisis le nom, l'icône, la couleur et l'ordre de chaque appareil, par glisser-déposer.
- Un seul fichier de moins de 150 Ko, rien à installer.
- Lecture seule : aucun réglage de tes appareils n'est modifié, aucun fichier Windows n'est touché, rien n'est envoyé sur Internet.

![Fenêtre de réglages](docs/reglages.png)

## Installer

1. Télécharge `BatteryBar.zip` dans la [dernière version](https://github.com/Numbred/BatteryBar/releases/latest).
2. Extrais-le dans un dossier que tu gardes.
3. Lance `BatteryBar.exe`. Les réglages s'ouvrent au premier lancement.

Le programme n'est pas encore signé, donc Windows peut afficher « Windows a protégé votre ordinateur ». Le zip est compilé par GitHub à partir du code de cette page, et tu peux aussi le compiler toi-même.

Clic gauche sur les pourcentages : réglages. Clic droit : menu et Quitter.

## Appareils compatibles

| Appareils | État |
| --- | --- |
| Souris Razer sans fil | Testé avec une Viper V3 Pro |
| Manettes Xbox en Bluetooth | Testé |
| Autres appareils Bluetooth dont Windows connaît la batterie | Devrait marcher |
| Logitech sans fil (Unifying, Bolt, Lightspeed) | Pas testé sur le matériel |
| Casques et souris SteelSeries | Pas testé sur le matériel |
| Casques HyperX et Corsair | Pas testé sur le matériel |
| Manettes Xbox sur dongle, DualSense et DualShock 4 | Pas testé sur le matériel |

La liste détaillée des modèles est dans [LISEZMOI.txt](LISEZMOI.txt). Si tu as un appareil « pas testé », [dis-moi s'il fonctionne](https://github.com/Numbred/BatteryBar/issues).

Conçu pour Windows 11. Windows 10 n'a pas été testé.

## Désinstaller

Désactive « Lancer au démarrage de Windows » dans les réglages, quitte BatteryBar par un clic droit, puis supprime le dossier. Le démarrage automatique est la seule modification faite à Windows, et seulement si tu l'actives.

## Compiler

Lance `build.cmd`. Il utilise le compilateur C# déjà présent dans Windows, sans rien télécharger. `BatteryBar.exe --test` lance les auto-tests, et `BatteryBar.exe --demo 40 2` affiche 40 appareils fictifs sur 2 lignes.

## Code signing policy

BatteryBar releases are **not signed yet**. We plan to apply to the SignPath Foundation. If the project is accepted, signed releases will use: free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- Every release is built from this repository by [GitHub Actions](.github/workflows/release.yml), and each signing request will be approved manually.
- Committers and reviewers: [Numbred](https://github.com/Numbred)
- Approvers: [Numbred](https://github.com/Numbred)

**Privacy policy:** this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

## Remerciements

La lecture des batteries s'appuie sur le travail de [OpenRazer](https://github.com/openrazer/openrazer), [Solaar](https://github.com/pwr-Solaar/Solaar), [HeadsetControl](https://github.com/Sapd/HeadsetControl), [rivalcfg](https://github.com/flozz/rivalcfg) et des pilotes du noyau Linux.

Projet indépendant, sans lien avec Razer, Logitech, Microsoft, Sony, SteelSeries, HyperX, Corsair ou toute autre marque citée.

## Licence

[GPL-3.0](LICENSE)
