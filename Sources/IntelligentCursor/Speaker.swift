import AVFoundation

/// Lit la réponse à voix haute, phrase par phrase, pendant qu'elle arrive.
@MainActor
final class Speaker {
    private let synth = AVSpeechSynthesizer()
    private var spokenCount = 0

    func reset() {
        synth.stopSpeaking(at: .immediate)
        spokenCount = 0
    }

    /// `text` est le texte affiché complet (il ne fait que grandir pendant le streaming).
    func update(with text: String, language: String, final: Bool) {
        let chars = Array(text)
        guard spokenCount < chars.count else { return }
        let pending = chars[spokenCount...]
        var end: Int? = nil
        if final {
            end = chars.count
        } else if let idx = pending.lastIndex(where: { ".!?\n:".contains($0) }) {
            end = idx + 1
        }
        guard let end, end > spokenCount else { return }
        let chunk = String(chars[spokenCount..<end])
        spokenCount = end
        speak(chunk, language: language)
    }

    private func speak(_ raw: String, language: String) {
        let clean = raw
            .replacingOccurrences(of: "**", with: "")
            .replacingOccurrences(of: "`", with: "")
            .replacingOccurrences(of: "#", with: "")
            .replacingOccurrences(of: "\n- ", with: "\n")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard !clean.isEmpty else { return }
        let u = AVSpeechUtterance(string: clean)
        u.voice = AVSpeechSynthesisVoice(language: language)
        u.rate = AVSpeechUtteranceDefaultSpeechRate * 1.05
        synth.speak(u)
    }
}
