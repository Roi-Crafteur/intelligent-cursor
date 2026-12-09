import AVFoundation
import Speech

/// Dictée en direct : micro -> transcription Apple (sur l'appareil quand c'est possible).
/// Les callbacks sont toujours renvoyés sur le thread principal.
final class SpeechRecognizer {
    var onPartial: (String) -> Void = { _ in }
    var onLevel: (Float) -> Void = { _ in }

    private let engine = AVAudioEngine()
    private var request: SFSpeechAudioBufferRecognitionRequest?
    private var task: SFSpeechRecognitionTask?
    private var latest = ""
    private var finalContinuation: CheckedContinuation<Void, Never>?
    private var isRunning = false

    static func requestPermissions() async -> Bool {
        let mic = await AVCaptureDevice.requestAccess(for: .audio)
        let speech = await withCheckedContinuation { (c: CheckedContinuation<Bool, Never>) in
            SFSpeechRecognizer.requestAuthorization { c.resume(returning: $0 == .authorized) }
        }
        return mic && speech
    }

    static var hasPermissions: Bool {
        AVCaptureDevice.authorizationStatus(for: .audio) == .authorized
            && SFSpeechRecognizer.authorizationStatus() == .authorized
    }

    func start(locale: String) throws {
        cancel()
        guard let recognizer = SFSpeechRecognizer(locale: Locale(identifier: locale)), recognizer.isAvailable else {
            throw NSError(domain: "Speech", code: 1, userInfo: [NSLocalizedDescriptionKey:
                "La reconnaissance vocale n'est pas disponible pour \(locale)."])
        }
        let req = SFSpeechAudioBufferRecognitionRequest()
        req.shouldReportPartialResults = true
        req.addsPunctuation = true
        request = req
        latest = ""

        let input = engine.inputNode
        let format = input.outputFormat(forBus: 0)
        Self.installTap(on: input, format: format, request: req) { [weak self] level in
            DispatchQueue.main.async { self?.onLevel(level) }
        }
        engine.prepare()
        try engine.start()
        isRunning = true

        task = recognizer.recognitionTask(with: req) { [weak self] result, error in
            DispatchQueue.main.async {
                guard let self else { return }
                if let result {
                    self.latest = result.bestTranscription.formattedString
                    self.onPartial(self.latest)
                }
                if error != nil || (result?.isFinal ?? false) {
                    self.finalContinuation?.resume()
                    self.finalContinuation = nil
                }
            }
        }
    }

    /// Arrête l'écoute et attend (au plus ~1,2 s) la transcription finale.
    func stop() async -> String {
        guard isRunning else { return latest }
        stopAudio()
        request?.endAudio()
        await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
            finalContinuation = c
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { [weak self] in
                self?.finalContinuation?.resume()
                self?.finalContinuation = nil
            }
        }
        task?.cancel()
        task = nil
        request = nil
        return latest.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    func cancel() {
        if isRunning { stopAudio() }
        task?.cancel()
        task = nil
        request = nil
        finalContinuation?.resume()
        finalContinuation = nil
    }

    private func stopAudio() {
        isRunning = false
        engine.stop()
        engine.inputNode.removeTap(onBus: 0)
    }

    /// Installé dans une fonction statique pour que la closure (appelée sur le thread audio)
    /// n'hérite d'aucun acteur.
    private static func installTap(on node: AVAudioInputNode, format: AVAudioFormat,
                                   request: SFSpeechAudioBufferRecognitionRequest,
                                   level: @escaping @Sendable (Float) -> Void) {
        node.installTap(onBus: 0, bufferSize: 1024, format: format) { buffer, _ in
            request.append(buffer)
            guard let data = buffer.floatChannelData?[0] else { return }
            let n = Int(buffer.frameLength)
            guard n > 0 else { return }
            var sum: Float = 0
            for i in 0..<n { sum += data[i] * data[i] }
            let rms = sqrt(sum / Float(n))
            let db = 20 * log10(max(rms, 0.000_01))
            level(max(0, min(1, (db + 50) / 40)))
        }
    }
}
