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
