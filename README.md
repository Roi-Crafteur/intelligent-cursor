# Intelligent Cursor

Un assistant qui vit à côté de ton curseur sur macOS. Il **voit ton écran** et répond à ce que tu lui demandes, à la voix ou à l'écrit, et il peut **pointer** les éléments dont il parle avec un curseur lumineux animé.

## Utilisation

Le raccourci se choisit dans **Réglages › Général** : une touche seule (⌘, ⌥, fn…) ou une combinaison (⌥ Espace, ⌃⇧K, F5…). Par défaut c'est **⌘ droit**. Les touches de gauche et de droite sont toujours distinguées (⌘ gauche reste libre pour tes raccourcis).

| Geste | Effet |
|---|---|
| **Maintenir** le raccourci et parler | Une pastille apparaît près du curseur : il écoute et filme l'écran. Relâche pour envoyer : elle devient une barre de chat et la réponse arrive dessous. |
| **Double appui** (touche seule) ou **appui bref** (combinaison) | Une barre de chat s'ouvre près du curseur pour écrire ta question. |
| Barre ouverte après une réponse | Tape une question de suivi directement dedans. |
| **Échap**, ou un clic ailleurs | Ferme. |
| **⌘ droit + C** (réponse affichée) | Copie la réponse. ⌘ gauche + C garde son comportement habituel. |
| **⌘ droit + I / N** (réponse affichée) | Insère la réponse dans le champ actif / nouvelle conversation. |
| **⌘ droit + T, R, E, G, H** (partout) | Traduire, Résumer, Expliquer, Corriger, Humaniser le texte surligné (sinon ce qui est sous le curseur). |
| Bouton **Insérer** | Colle la réponse dans le champ actif de l'app au premier plan (remplace la sélection), puis remet ton presse-papiers comme avant. |
| **Actions rapides** (barre vide) | Traduire, Résumer, Expliquer, Corriger : sur le texte sélectionné s'il y en a, sinon sur ce qui est sous le curseur. |

**Réponse pure** : quand la question a un résultat précis (une valeur, un mot, une traduction, un texte corrigé, une commande…), Claude le place dans un champ à part, en haut de la bulle. C'est ce champ que copient ⌘ droit + C et le bouton Insérer.

**Sélection** : le texte sélectionné au moment du raccourci est lu via l'Accessibilité, sans toucher au presse-papiers. S'il y en a, un double appui (ou un maintien sans parler) l'envoie **tout de suite** à Claude, sans rien écrire et sans prendre le clavier de la page. Si tu parles pendant le maintien, ta question porte sur ce texte. Option « Envoi immédiat du texte surligné » dans Réglages › Général.

Une touche seule utilisée dans un raccourci (⌘C, ⌘Tab, ⌘-clic…) ne déclenche rien. Une combinaison choisie est interceptée : elle n'arrive pas à l'app au premier plan.

### Tout se personnalise (Réglages › Commandes)

Chaque action a son raccourci : copier, insérer, nouvelle conversation, fermer, valider l'agent, actions rapides, historique, réglages, et activer/couper chaque mode. Par défaut, les raccourcis sont **liés au déclencheur** (icône 🔗) : si tu passes de ⌘ droit à ⌘ gauche, Copier devient ⌘ gauche + C, et ainsi de suite. Clique sur un raccourci puis appuie sur une touche : seule, elle s'ajoute au déclencheur ; avec ⌘ ⌥ ⌃ ⇧, la combinaison est utilisée telle quelle. Les conflits sont signalés. Un raccourci n'est intercepté que lorsqu'il a un sens (Copier seulement quand une réponse est affichée, par exemple).

## Modes

- **Mode discret** : interface minimale (petite barre, pas d'animation, pas de voix, pas d'étiquette sur le pointeur). La réponse s'efface seule après 10 s, sauf si la souris est dessus.
- **Mode privé** : rien n'est enregistré, ni historique ni mémoire de conversation. Une icône 👁‍🗨 barrée s'affiche dans la barre.
- **Bulle traversante** (activée par défaut) : la souris passe à travers la bulle, donc la page dessous ne voit jamais le curseur la quitter (survols, menus au survol…). Maintiens **⌥** pour cliquer sur la bulle. Quand tu écris dans la barre, elle est cliquable normalement.
- **Recherche web et API gratuites** : pour l'actualité, la météo, les cours, Wikipédia… Claude utilise la recherche web d'Anthropic (environ 0,01 $ par recherche) ou des API publiques gratuites et sans clé (Open-Meteo, Frankfurter, Wikipédia, Nager.Date, CoinGecko, api.gouv.fr…, issues de la liste [public-apis](https://github.com/public-apis/public-apis)). Seule une liste blanche de domaines est autorisée.
- **Humanize** (bouton ✍︎ de la barre, menu ✦, ou Réglages › Intelligence) : réponses en 2 ou 3 phrases, naturelles et humaines, un peu générales et approximatives, comme écrites rapidement, mais toujours correctes. L'action rapide **Humaniser** réécrit un texte sélectionné dans ce style.
- **Historique** (menu ✦ › Historique…, ⌘Y) : recherche, miniature de l'écran, question, réponse, copie, suppression. Stocké uniquement sur ce Mac (`~/Library/Application Support/IntelligentCursor/History`).

## Pièces jointes

Glisse des fichiers ou un dossier sur la bulle, ou clique sur le trombone de la barre. Si des fichiers ou un dossier sont sélectionnés dans le Finder quand tu appelles l'app, ils sont joints automatiquement ; macOS demande une fois l'autorisation de piloter le Finder, et l'option se coupe dans Réglages › Général.

- Claude lit le texte, le code, les documents Word, les PDF et les images.
- Pour un dossier, il reçoit l'arborescence et le contenu des fichiers lisibles. Les dossiers lourds comme node_modules ou .git sont ignorés, et la taille est limitée.
- Les autres fournisseurs reçoivent le texte (PDF compris) et les images.

## Mode Agent

Active le bouton ⌖ dans la barre (ou menu ✦ › Mode Agent) : ta demande devient une tâche, et Claude utilise ta souris et ton clavier pour la réaliser (outil « computer use »).

Par sécurité, le bouton ⌖ n'arme l'agent que pour la bulle en cours, et le menu ✦ › Mode Agent reste actif seulement jusqu'à la fermeture de l'app : il est toujours désactivé au lancement. Chaque action de l'agent (type d'action, cible, app au premier plan, jamais le texte tapé) est écrite dans le journal de diagnostic.

- Deux modes (Réglages › Général › Mode Agent, ou menu ✦ › « Agent : agir sans demander ») :
  - **Demander** (par défaut) : chaque clic ou frappe est soumis à ton accord. **↩** pour autoriser, « Tout autoriser » pour le reste de la tâche, ou sa flèche › « Toujours » pour passer en automatique.
  - **Automatique** : l'agent agit librement, sans rien demander (badge AUTO dans la bulle).
- **Échap** arrête tout, à tout moment.
- **Pause / reprise** (déclencheur + P, réglable dans Réglages › Commandes) : l'agent s'arrête après l'action en cours et tu as la main. Écris une précision dans la bulle si tu veux, puis ↩ ou le même raccourci pour reprendre. Après une tâche terminée ou arrêtée (déclencheur + S), ce raccourci la relance avec toute la conversation. Une nouvelle consigne écrite dans la bulle continue aussi la même conversation.
- Outils en plus des clics et du clavier :
  - ouvrir une app par son nom ;
  - lister les fenêtres et passer à l'une d'elles, même réduite ou sur un autre Space ;
  - exécuter une commande sur le Mac et lire le résultat ;
  - taper touche par touche dans une machine virtuelle ou un bureau à distance (automatique quand une VM est au premier plan) ;
  - lire le presse-papiers et y écrire.
- Pour un TP, l'agent ouvre le terminal ou la fenêtre de la VM, tape chaque commande, appuie sur ↩ et lit le résultat à l'écran avant de passer à la suivante. La VM doit utiliser la même disposition de clavier que le Mac.
- Claude s'arrête et te demande avant tout paiement, envoi de message, suppression ou saisie de mot de passe. Le texte affiché à l'écran est traité comme une donnée, pas comme un ordre.
- Il agit sur ton vrai Mac : garde un œil dessus, surtout avec « Tout autoriser ».
- Chaque étape coûte une capture d'écran (environ 2 centimes) ; une tâche de 10 étapes coûte environ 20 à 40 centimes.

## Ce qui le rend meilleur

- **Voix + écran en même temps** : tant que tu maintiens ⌘, il prend une image toutes les 1,5 s (4 max). Claude voit donc ce qui se passe pendant que tu parles, comme une courte vidéo.
- **Il pointe** : Claude place des repères dans sa réponse, et une flèche animée vole jusqu'au bouton ou au menu concerné, avec une étiquette.
- **Il sait où est ta souris** : « c'est quoi ça ? » vise ce qui est sous le curseur.
- **Réponse en direct** : le texte s'affiche au fur et à mesure dans une bulle Liquid Glass. La lecture à voix haute est disponible en option.
- **Discret** : ses propres fenêtres n'apparaissent jamais dans les captures, et la clé API est rangée dans le Trousseau.

## Installation

Il faut macOS 14 ou plus récent et Xcode (ou les Command Line Tools).

```bash
./scripts/build.sh
open "build/Intelligent Cursor.app"
```

Au premier lancement :
1. Colle ta **clé API Anthropic** dans les réglages ([créer une clé](https://platform.claude.com/settings/keys)).
2. Accorde les autorisations demandées : **Accessibilité** (raccourci ⌘), **Enregistrement de l'écran**, **Micro et reconnaissance vocale**.
3. Quitte l'app et relance-la une fois après avoir autorisé l'enregistrement de l'écran.

Conseil : copie l'app dans `/Applications`. L'icône ✦ dans la barre des menus donne accès aux réglages.

### Garder les autorisations entre deux compilations

macOS lie les autorisations à la signature de l'app. `build.sh` signe automatiquement avec ton certificat « Apple Development » s'il existe (sinon un certificat nommé `IntelligentCursor Dev`). Les autorisations restent alors valables d'une compilation à l'autre. Sans certificat, la signature ad hoc les fait sauter à chaque fois.

Si le raccourci ne répond pas, ouvre le menu ✦ : la première ligne indique s'il est actif. Journal de diagnostic :

```bash
log stream --level debug --predicate 'subsystem == "app.intelligentcursor.mac"'
```

## Mises à jour automatiques

1. Crée un dépôt GitHub pour l'app, puis indique « propriétaire/nom » dans **Réglages › Général › Mises à jour**.
2. Pour publier une version : `./scripts/release.sh 1.1 "Notes"` (il faut [GitHub CLI](https://cli.github.com), `brew install gh` puis `gh auth login`). Le script incrémente la version, compile, signe, zippe, puis crée la Release.
3. Les apps installées vérifient toutes les 6 h, téléchargent la nouvelle version et proposent **Installer et redémarrer**. Si tu choisis **Plus tard**, elle s'installe quand tu quittes l'app.

Une mise à jour n'est installée que si elle est signée par le même certificat que l'app actuelle. Une archive modifiée ou signée par quelqu'un d'autre est refusée, et tes autorisations macOS sont conservées.

## Réglages

- **Modèle** : Claude Opus 5.5 par défaut, Sonnet 5.5 ou Haiku 5.5 pour aller plus vite et payer moins.
- **Effort de réflexion** : « Rapide » par défaut, adapté à un assistant de curseur.
- **Instructions personnalisées** : un pré-prompt appliqué à chaque question (ex. « réponds uniquement par la réponse », « n'écris rien, montre-moi seulement »). Des modèles sont proposés en un clic.
- **Raccourci**, **langue de la voix**, **mode vidéo**, **pointage**, **lecture à voix haute**.

## Coût indicatif

Une capture correspond à environ 4 800 tokens. Une question avec 1 capture sur Opus 5.5 coûte environ 2 à 3 centimes. En mode vidéo (jusqu'à 4 captures), compte jusqu'à environ 8 centimes. Le cache rend les questions de suivi moins chères.

## Architecture

```
Sources/IntelligentCursor/
  AppDelegate.swift       barre des menus, câblage
  HotkeyMonitor.swift     ⌘ maintenu / double ⌘ / Échap, partout dans le système
  ScreenCapturer.swift    ScreenCaptureKit + redimensionnement exact pour Claude
  SpeechRecognizer.swift  dictée en direct (framework Speech d'Apple)
  ClaudeClient.swift      API Messages en streaming (SSE)
  Assistant.swift         orchestration, prompt système, balises de pointage
  Speaker.swift           lecture à voix haute phrase par phrase
  UI/                     bulle, orbe, pointeur animé, réglages
```

Pour brancher un autre fournisseur, c'est `ClaudeClient.swift` qu'il faut remplacer : le reste de l'app ne dépend que de sa fonction `stream`.
