# Intelligent Cursor pour Windows

Assistant IA au curseur : maintiens une touche pour parler, double-appuie pour écrire. Claude voit l'écran sous la souris et répond dans une bulle.

## Installation

1. Copie `IntelligentCursor-Windows.exe` où tu veux (par exemple sur le Bureau) et double-clique dessus.
2. Si Windows affiche « Windows a protégé votre ordinateur », clique sur **Informations complémentaires** puis **Exécuter quand même**. L'app n'est pas signée, c'est normal.
3. L'app vit dans la zone de notification, en bas à droite (l'icône est parfois cachée sous la flèche ^). Au premier lancement, les réglages s'ouvrent : colle ta clé API Anthropic dans **Intelligence**.
4. Dans l'onglet **Autorisations**, active :
   - le **Microphone** ;
   - la **Reconnaissance vocale en ligne** ;
   - la **langue de dictée** (français).

## Autres IA

Dans **Réglages › Intelligence › Fournisseur**, tu peux répondre avec une autre IA que Claude :
- en ligne : ChatGPT (OpenAI), Gemini (Google), NVIDIA NIM, Mistral, Groq, DeepSeek, Grok (xAI), OpenRouter ;
- sur ton PC : un modèle local avec Ollama ou LM Studio ;
- n'importe quel serveur compatible OpenAI.

Colle la clé du fournisseur, puis choisis un modèle. **Charger la liste** affiche les modèles disponibles ; prends-en un qui lit les images pour qu'il voie ton écran. La recherche web et le mode Agent restent avec Claude.

## Utilisation

| Geste | Effet |
|---|---|
| Maintenir **Ctrl droit** | Parler. Relâche pour envoyer. |
| Double-appui sur **Ctrl droit** | Écrire une question |
| **Échap** | Fermer ou arrêter |
| **Maj** + clic | Cliquer dans la bulle (elle laisse passer les clics sinon) |
| Texte surligné + raccourci | Envoyer la sélection (Résumer, Traduire, Corriger…) |

Tous les raccourcis se changent dans **Réglages › Commandes**. Le déclencheur peut être n'importe quelle touche modificatrice : Ctrl, Alt, Maj ou Win, côté gauche ou droit, AltGr compris. Il peut aussi être la touche **Copilot**, une touche F, la touche Menu ou une combinaison.

## Pièces jointes

Glisse des fichiers ou un dossier sur la bulle, ou clique sur le trombone de la barre. Si des fichiers ou un dossier sont sélectionnés dans l'Explorateur (ou sur le Bureau) quand tu appelles l'app, ils sont joints automatiquement ; l'option se coupe dans Réglages › Général.

- Claude lit le texte, le code, les documents Word, les PDF et les images.
- Pour un dossier, il reçoit l'arborescence et le contenu des fichiers lisibles. Les dossiers lourds comme node_modules, .git, bin ou obj sont ignorés, et la taille est limitée.
- Les autres fournisseurs reçoivent le texte et les images, mais pas les PDF.

## Mode Agent : apps, fenêtres, terminal et VM

En mode Agent, Claude peut :

- ouvrir une app par son nom (Terminal, PowerShell, VirtualBox, VMware, Chrome…) ;
- lister les fenêtres ouvertes et passer à l'une d'elles, même réduite ou sur un autre bureau virtuel ;
- changer de bureau virtuel (Ctrl+Win+←/→) ;
- exécuter une commande sur le PC et en lire le résultat (sans fenêtre) ;
- taper dans une machine virtuelle ou un bureau à distance, touche par touche.

Exemple pour un TP : « Ouvre un terminal dans la VM Debian et lance `ip a` puis `ping -c 3 8.8.8.8` ». L'agent passe à la fenêtre de la VM, tape chaque commande, appuie sur Entrée et lit le résultat à l'écran avant de passer à la suivante.

**Pause / reprise** : déclencheur + P, réglable dans Réglages › Commandes. L'agent s'arrête après l'action en cours et tu as la main, par exemple pour taper un mot de passe. Écris une précision dans la bulle si tu veux, puis Entrée ou le même raccourci pour reprendre. Déclencheur + S arrête l'agent, mais il garde la conversation : le raccourci Pause, ou une nouvelle consigne écrite dans la bulle, le relance là où il en était.

L'agent peut aussi lire le presse-papiers et y écrire : pratique pour lire une longue sortie de commande ou coller un script entier dans une VM dont le presse-papiers est partagé.

Chaque commande s'affiche en entier avant d'être lancée, sauf si tu as choisi « Tout autoriser ». La VM doit utiliser la même disposition de clavier que le PC (AZERTY des deux côtés).

## En cas de problème

- Journal : `%LOCALAPPDATA%\IntelligentCursor\log.txt`. Colle ce chemin dans l'explorateur et envoie le fichier.
- Réglages : `%APPDATA%\IntelligentCursor`. La clé API est chiffrée pour ta session Windows.
- Pour quitter : clic droit sur l'icône de la zone de notification, puis **Quitter**.

## Compiler

Il faut le SDK .NET 10. Ça compile aussi depuis macOS.

```sh
cd Windows/IntelligentCursor
dotnet publish -c Release -r win-x64
# → bin/Release/net10.0-windows10.0.19041.0/win-x64/publish/IntelligentCursor.exe
```

Pour les mises à jour automatiques, joins l'exe à la release GitHub sous un nom qui contient « windows », par exemple `IntelligentCursor-Windows.exe`.
