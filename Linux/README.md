# Intelligent Cursor pour Linux

Assistant au curseur : maintiens **Ctrl droit** pour poser une question à voix haute sur ce qui est à l'écran,
double-appuie pour l'écrire. Mêmes fonctions que sur Mac et Windows (mode Agent, question silencieuse,
écrire la réponse à l'écran, historique…).

## Installation

```sh
tar xzf IntelligentCursor-Linux-x64.tar.gz
cd intelligent-cursor
./install.sh              # ou ./install.sh --autostart pour le lancer à chaque session
```

Aucun droit administrateur n'est nécessaire. L'app s'installe dans `~/.local/bin`, apparaît dans le menu des
applications, et se met à jour toute seule. Désinstaller : `./install.sh --uninstall`.

Au premier lancement, colle ta clé API dans **Réglages › Modèle et réponses**.

## Ce dont l'app a besoin

| | X11 | Wayland (Ubuntu, Fedora… par défaut) |
|---|---|---|
| Raccourci global | fonctionne tel quel | **Réglages › Autorisations › Configurer…** (mot de passe administrateur, puis se reconnecter) |
| Mode Agent, « Écrire au clic » | fonctionne tel quel | idem |
| Capture de l'écran | directe | portail du bureau (GNOME/KDE demandent l'autorisation une fois) |

- **Micro** : `parecord` (paquet `pulseaudio-utils`), `pw-record` ou `arecord`.
- **Reconnaissance vocale** : hors ligne (Whisper), le modèle se télécharge dans **Réglages › Autorisations**.
- **Lecture à voix haute** : `spd-say` (paquet `speech-dispatcher`) ou `espeak-ng`.
- **Icône dans la barre** : KDE, XFCE, Cinnamon… ; sous GNOME, il faut l'extension « AppIndicator »
  (installée d'office sur Ubuntu).

Sans accès au clavier sous Wayland, on peut aussi créer un raccourci dans les paramètres du bureau qui lance
`intelligent-cursor --tap` (barre de chat) ou `intelligent-cursor --listen` (parler).

## Limites propres à Linux

- Les fenêtres de l'app ne peuvent pas être cachées des partages d'écran (visio) : la bulle y est visible.
- Sous Wayland, un raccourci n'est pas « avalé » : la touche arrive aussi à l'application ouverte.
- Sous Wayland, `list_windows` (mode Agent) ne voit que les fenêtres X11.

## En cas de problème

**Réglages › Journal › Exporter…**, puis envoie le fichier. Il ne contient ni ta clé API, ni tes questions,
ni tes réponses.
