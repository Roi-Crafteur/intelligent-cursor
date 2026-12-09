import Foundation

/// Exécute du code du MainActor depuis un callback AppKit / Timer / GCD qui tourne déjà sur le thread principal.
///
/// Remplace `MainActor.assumeIsolated`, dont la vérification d'exécuteur faisait planter l'app
/// (EXC_BAD_ACCESS dans `swift_task_isMainExecutorImpl`, appelé depuis le minuteur de la bulle).
/// On vérifie nous-mêmes qu'on est bien sur le thread principal, puis on appelle la closure directement.
@inline(__always)
func onMainThread<T>(_ body: @MainActor () -> T) -> T {
    precondition(Thread.isMainThread, "onMainThread appelé hors du thread principal")
    return withoutActuallyEscaping(body) { fn in
        unsafeBitCast(fn, to: (() -> T).self)()
    }
}

/// Planifie du code du MainActor sur le thread principal, après un délai éventuel.
func onMain(after delay: TimeInterval = 0, _ body: @escaping @MainActor () -> Void) {
    let work = { onMainThread(body) }
    if delay <= 0 { DispatchQueue.main.async(execute: work) }
    else { DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: work) }
}
