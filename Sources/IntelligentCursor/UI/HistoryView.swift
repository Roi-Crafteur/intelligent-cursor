import SwiftUI

struct HistoryView: View {
    @ObservedObject var store = HistoryStore.shared
    /// Reprend la conversation d'une entrée dans la bulle.
    var onResume: (HistoryEntry) -> Void = { _ in }
    @State private var selection: HistoryEntry.ID?
    @State private var search = ""
    @State private var confirmClear = false

    private var filtered: [HistoryEntry] {
        let q = search.trimmingCharacters(in: .whitespaces)
        guard !q.isEmpty else { return store.entries }
        return store.entries.filter {
            $0.question.localizedCaseInsensitiveContains(q) || $0.answer.localizedCaseInsensitiveContains(q)
        }
    }

    var body: some View {
        NavigationSplitView {
            List(selection: $selection) {
                ForEach(groups, id: \.0) { title, items in
                    Section(title) {
                        ForEach(items) { e in
                            HistoryRow(entry: e).tag(e.id)
                                .contextMenu {
                                    Button("Reprendre la conversation") { onResume(e) }
                                        .disabled(!PastConversations.isRecent(e))
                                    Button("Copier la réponse") { copy(e.answer) }
                                    Button("Supprimer", role: .destructive) { store.delete(e.id) }
                                }
                        }
                    }
                }
            }
            .searchable(text: $search, placement: .sidebar, prompt: "Rechercher")
            .navigationSplitViewColumnWidth(min: 260, ideal: 300)
            .overlay {
                if store.entries.isEmpty {
                    ContentUnavailableView("Aucun historique", systemImage: "clock",
                                           description: Text("Tes questions et réponses apparaîtront ici.\nRien n'est enregistré en mode privé."))
                }
            }
        } detail: {
            if let id = selection, let e = store.entries.first(where: { $0.id == id }) {
                HistoryDetail(entry: e, image: store.thumbnailImage(for: e), onResume: { onResume(e) }) {
                    store.delete(e.id)
                    selection = nil
                }
            } else {
                ContentUnavailableView("Sélectionne une entrée", systemImage: "text.bubble")
            }
        }
        .toolbar {
            ToolbarItem {
                Button { confirmClear = true } label: { Label("Tout effacer", systemImage: "trash") }
                    .disabled(store.entries.isEmpty)
                    .help("Effacer tout l'historique")
            }
        }
        .confirmationDialog("Effacer tout l'historique ?", isPresented: $confirmClear) {
            Button("Tout effacer", role: .destructive) { store.clear(); selection = nil }
        } message: {
            Text("Les questions, réponses et miniatures seront supprimées de ce Mac.")
        }
        .frame(minWidth: 820, minHeight: 520)
    }

    private var groups: [(String, [HistoryEntry])] {
        let cal = Calendar.current
        var out: [(String, [HistoryEntry])] = []
        for e in filtered {
            let title: String
            if cal.isDateInToday(e.date) { title = "Aujourd'hui" }
            else if cal.isDateInYesterday(e.date) { title = "Hier" }
            else { title = e.date.formatted(.dateTime.day().month(.wide).year()) }
            if out.last?.0 == title { out[out.count - 1].1.append(e) } else { out.append((title, [e])) }
        }
        return out
    }

    private func copy(_ s: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(s, forType: .string)
    }
}

private struct HistoryRow: View {
    var entry: HistoryEntry

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 5) {
                if entry.kind == .agent {
                    Image(systemName: "cursorarrow.click.2").font(.system(size: 10)).foregroundStyle(Palette.accent)
                }
                Text(entry.question).font(.system(size: 13, weight: .medium)).lineLimit(1)
            }
            Text(entry.answer.isEmpty ? "—" : entry.answer)
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                .lineLimit(2)
            Text(entry.date.formatted(date: .omitted, time: .shortened))
                .font(.system(size: 10.5))
                .foregroundStyle(.tertiary)
        }
        .padding(.vertical, 3)
    }
}

private struct HistoryDetail: View {
    var entry: HistoryEntry
    var image: NSImage?
    var onResume: () -> Void
    var onDelete: () -> Void
    @State private var copied = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 18) {
                VStack(alignment: .leading, spacing: 6) {
                    Text(entry.question).font(.system(size: 20, weight: .semibold)).textSelection(.enabled)
                    Text(meta).font(.system(size: 12)).foregroundStyle(.secondary)
                }
                if let image {
                    Image(nsImage: image)
                        .resizable()
                        .aspectRatio(contentMode: .fit)
                        .frame(maxWidth: .infinity, maxHeight: 260)
                        .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(.primary.opacity(0.08)))
                }
                MarkdownText(text: entry.answer)
                HStack {
                    Button(action: onResume) {
                        Label("Reprendre la conversation", systemImage: "arrow.uturn.forward")
                    }
                    .buttonStyle(.borderedProminent)
                    .disabled(!resumable)
                    .help(resumable
                          ? "Rouvre la bulle avec cette conversation\(exchanges > 1 ? " (\(exchanges) échanges)" : "") : tu continues là où tu t'étais arrêté."
                          : resumeUnavailable)
                    Button(copied ? "Copié" : "Copier la réponse") {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(entry.answer, forType: .string)
                        copied = true
                    }
                    Spacer()
                    Button("Supprimer", role: .destructive, action: onDelete)
                }
                .padding(.top, 4)
            }
            .padding(28)
            .frame(maxWidth: 720, alignment: .leading)
        }
        .onChange(of: entry.id) { _, _ in copied = false }
    }

    private var resumable: Bool { PastConversations.isRecent(entry) && !Prefs.privateMode }
    private var exchanges: Int { PastConversations.exchanges(of: entry).count }

    private var resumeUnavailable: String {
        if Prefs.privateMode { return "Indisponible en mode privé." }
        let d = Prefs.historyContextDays
        return d == 0 ? "La reprise des conversations est désactivée (Réglages › Général)."
            : "Conversation de plus de \(d) jour\(d > 1 ? "s" : "") : augmente la durée dans Réglages › Général."
    }

    private var meta: String {
        var parts = [entry.date.formatted(date: .long, time: .shortened), entry.model]
        if entry.kind == .agent { parts.append("Mode Agent") }
        if entry.captures > 0 { parts.append("\(entry.captures) capture\(entry.captures > 1 ? "s" : "")") }
        if exchanges > 1 { parts.append("conversation de \(exchanges) échanges") }
        return parts.filter { !$0.isEmpty }.joined(separator: " · ")
    }
}
